using System.Runtime.InteropServices;
using LeopardBar.Core.Panel;
using Microsoft.Win32.SafeHandles;

namespace LeopardBar.Sources.Panel;

/// <summary>
/// The panel's COM port through plain Win32 overlapped I/O.
/// <para>Why not System.IO.Ports: its background event thread threw an unhandled
/// <see cref="OperationCanceledException"/> after the panel was unplugged, which killed the agent, and its Open blocked
/// for tens of seconds while a replugged panel was still booting. Here every operation has a timeout, I/O errors surface
/// as <see cref="IOException"/> on the calling thread only, and opening runs on a worker thread that is abandoned after a
/// deadline.</para>
/// Port setup matches the vendor app: 2000000 baud, 8N1, DTR on. One <see cref="Write"/> is one WriteFile call.
/// </summary>
public sealed unsafe partial class Win32SerialPort : IPortIO
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint FileFlagOverlapped = 0x40000000;
    private const int ErrorFileNotFound = 2;
    private const int ErrorAccessDenied = 5;
    private const int ErrorIoPending = 997;
    private const uint WaitTimeout = 0x102;
    private const uint PurgeTxClear = 0x4;
    private const uint PurgeRxClear = 0x8;
    private const uint MaxDword = 0xFFFFFFFF;
    private const int WriteTimeoutMs = 1500;
    private const int ReadBufferSize = 4096;

    // Ports whose I/O was abandoned stay referenced forever, so the kernel can still complete into their OVERLAPPED
    // blocks and buffers. This only grows when the panel stops answering, which is rare.
    private static readonly List<Win32SerialPort> Abandoned = [];

    private readonly SafeFileHandle _handle;
    private readonly object _writeGate = new();
    private readonly object _readGate = new();

    // OVERLAPPED blocks live on the pinned object heap: they stay valid while an operation is in flight even if
    // Dispose runs on another thread, and the GC frees them once nothing references this port.
    private readonly byte[] _writeOverlapped = GC.AllocateArray<byte>(sizeof(NativeOverlapped), pinned: true);
    private readonly byte[] _readOverlapped = GC.AllocateArray<byte>(sizeof(NativeOverlapped), pinned: true);

    // Reads land here, never in the caller's buffer, so an abandoned read cannot write into memory the GC reuses.
    private readonly byte[] _readBuffer = GC.AllocateArray<byte>(ReadBufferSize, pinned: true);
    private byte[] _writeBuffer = GC.AllocateUninitializedArray<byte>(512 * 1024, pinned: true);
    private readonly ManualResetEvent _writeDone = new(false);
    private readonly ManualResetEvent _readDone = new(false);
    private int _readTimeout = -1;
    private volatile bool _disposed;
    private volatile bool _broken;

    private Win32SerialPort(SafeFileHandle handle, string portName)
    {
        _handle = handle;
        PortName = portName;
    }

    public string PortName { get; }

    /// <summary>
    /// Opens and configures the port on a worker thread. Throws <see cref="TimeoutException"/> when that takes longer than
    /// <paramref name="timeout"/>; the worker then closes the port by itself whenever the blocked call returns.
    /// </summary>
    public static Win32SerialPort Open(string portName, TimeSpan timeout)
    {
        ArgumentException.ThrowIfNullOrEmpty(portName);
        Win32SerialPort? result = null;
        Exception? error = null;
        bool abandoned = false;
        object gate = new();
        var worker = new Thread(() =>
        {
            Win32SerialPort? port = null;
            Exception? failure = null;
            try
            {
                port = OpenCore(portName);
            }
            catch (Exception ex)
            {
                // Any failure goes back to the caller; an exception escaping this worker thread would end the process.
                failure = ex is IOException or UnauthorizedAccessException ? ex : new IOException($"Opening {portName} failed: {ex.Message}", ex);
            }

            lock (gate)
            {
                if (abandoned)
                {
                    port?.Dispose();
                    return;
                }

                result = port;
                error = failure;
            }
        })
        { IsBackground = true, Name = "serial-open" };
        worker.Start();
        bool finished = worker.Join(timeout);
        lock (gate)
        {
            if (!finished && result is null && error is null)
            {
                abandoned = true;
                throw new TimeoutException($"Opening {portName} did not finish within {timeout.TotalSeconds:F0} s.");
            }
        }

        return result ?? throw error!;
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        lock (_writeGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ThrowIfBroken();

            // Writes go through a pinned buffer owned by the port, like reads: an abandoned write may still be read by
            // usbser after this method returns, and the caller's array could by then be moved or reused by the GC. After
            // an abandon the port is broken, so the buffer is never replaced while the kernel may still use it.
            if (_writeBuffer.Length < data.Length)
            {
                _writeBuffer = GC.AllocateUninitializedArray<byte>(Math.Max(data.Length, _writeBuffer.Length * 2), pinned: true);
            }

            data.CopyTo(_writeBuffer);
            fixed (byte* p = _writeBuffer)
            fixed (byte* ovBytes = _writeOverlapped)
            {
                var ov = (NativeOverlapped*)ovBytes;
                *ov = default;
                _writeDone.Reset();
                ov->EventHandle = _writeDone.SafeWaitHandle.DangerousGetHandle();
                uint written;
                if (!WriteFile(_handle, p, (uint)data.Length, null, ov))
                {
                    int err = Marshal.GetLastPInvokeError();
                    if (err != ErrorIoPending)
                    {
                        throw Error("WriteFile", err);
                    }
                }

                if (!_writeDone.WaitOne(WriteTimeoutMs))
                {
                    // The panel stopped taking data (seen right after a replug while its firmware boots). Waiting for the
                    // cancel to complete can block for tens of seconds inside usbser, so abandon the request instead.
                    Abandon(ov);
                    throw new IOException($"Write to {PortName} timed out after {WriteTimeoutMs} ms.");
                }

                if (!GetOverlappedResult(_handle, ov, &written, false))
                {
                    throw Error("WriteFile", Marshal.GetLastPInvokeError());
                }

                if (written != data.Length)
                {
                    throw new IOException($"Short write to {PortName}: {written} of {data.Length} bytes.");
                }
            }
        }
    }

    public int Read(Span<byte> buffer, int timeoutMs)
    {
        lock (_readGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ThrowIfBroken();
            SetReadTimeout(Math.Max(0, timeoutMs));
            int count = Math.Min(buffer.Length, ReadBufferSize);
            fixed (byte* p = _readBuffer)
            fixed (byte* ovBytes = _readOverlapped)
            {
                var ov = (NativeOverlapped*)ovBytes;
                *ov = default;
                _readDone.Reset();
                ov->EventHandle = _readDone.SafeWaitHandle.DangerousGetHandle();
                uint read;
                if (!ReadFile(_handle, p, (uint)count, null, ov))
                {
                    int err = Marshal.GetLastPInvokeError();
                    if (err != ErrorIoPending)
                    {
                        throw Error("ReadFile", err);
                    }
                }

                // COMMTIMEOUTS ends the read on the first byte or after timeoutMs; the extra second is a safety net.
                if (!_readDone.WaitOne(timeoutMs + 1000))
                {
                    Abandon(ov);
                    throw new IOException($"Read from {PortName} did not return after {timeoutMs + 1000} ms.");
                }

                if (!GetOverlappedResult(_handle, ov, &read, false))
                {
                    throw Error("ReadFile", Marshal.GetLastPInvokeError());
                }

                _readBuffer.AsSpan(0, (int)read).CopyTo(buffer);
                return (int)read;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Cancel both directions so blocked threads return, then close. The events and OVERLAPPED blocks are left to the
        // GC because a thread may still be inside GetOverlappedResult for a moment.
        _ = CancelIoEx(_handle, null);
        _handle.Dispose();
    }

    private void ThrowIfBroken()
    {
        if (_broken)
        {
            throw new IOException($"{PortName} stopped responding; reopen the port.");
        }
    }

    private void Abandon(NativeOverlapped* ov)
    {
        _broken = true;
        _ = CancelIoEx(_handle, ov);
        lock (Abandoned)
        {
            Abandoned.Add(this);
        }
    }

    private static Win32SerialPort OpenCore(string portName)
    {
        SafeFileHandle handle = CreateFileW(@"\\.\" + portName, GenericRead | GenericWrite, 0, 0, OpenExisting, FileFlagOverlapped, 0);
        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw err switch
            {
                ErrorFileNotFound => new FileNotFoundException($"{portName} does not exist (panel unplugged or still enumerating)."),
                ErrorAccessDenied => new UnauthorizedAccessException($"{portName} is in use by another program."),
                _ => Error("CreateFile " + portName, err),
            };
        }

        var port = new Win32SerialPort(handle, portName);
        try
        {
            port.Configure();
        }
        catch
        {
            port.Dispose();
            throw;
        }

        return port;
    }

    private void Configure()
    {
        _ = SetupComm(_handle, 64 * 1024, 1024 * 1024);
        var dcb = new Dcb { Length = (uint)sizeof(Dcb) };
        if (!GetCommState(_handle, &dcb))
        {
            throw Error("GetCommState", Marshal.GetLastPInvokeError());
        }

        dcb.BaudRate = 2_000_000;
        dcb.ByteSize = 8;
        dcb.Parity = 0;
        dcb.StopBits = 0;

        // fBinary (bit 0) and fDtrControl = DTR_CONTROL_ENABLE (bits 4-5 = 1). No flow control, RTS off, no abort on error.
        dcb.Flags = 0x1 | (0x1 << 4);
        if (!SetCommState(_handle, &dcb))
        {
            throw Error("SetCommState", Marshal.GetLastPInvokeError());
        }

        SetReadTimeout(200);
        _ = PurgeComm(_handle, PurgeRxClear | PurgeTxClear);
    }

    private void SetReadTimeout(int timeoutMs)
    {
        if (timeoutMs == _readTimeout)
        {
            return;
        }

        // timeoutMs > 0: return as soon as any byte arrives, or after timeoutMs with nothing.
        // timeoutMs = 0: return immediately with whatever is buffered.
        var t = timeoutMs > 0
            ? new CommTimeouts { ReadIntervalTimeout = MaxDword, ReadTotalTimeoutMultiplier = MaxDword, ReadTotalTimeoutConstant = (uint)timeoutMs }
            : new CommTimeouts { ReadIntervalTimeout = MaxDword };
        if (!SetCommTimeouts(_handle, &t))
        {
            throw Error("SetCommTimeouts", Marshal.GetLastPInvokeError());
        }

        _readTimeout = timeoutMs;
    }

    private static IOException Error(string what, int code) =>
        new($"{what} failed: {Marshal.GetPInvokeErrorMessage(code)} (error {code}).", code);

    [StructLayout(LayoutKind.Sequential)]
    private struct Dcb
    {
        public uint Length;
        public uint BaudRate;
        public uint Flags;
        public ushort Reserved;
        public ushort XonLim;
        public ushort XoffLim;
        public byte ByteSize;
        public byte Parity;
        public byte StopBits;
        public byte XonChar;
        public byte XoffChar;
        public byte ErrorChar;
        public byte EofChar;
        public byte EvtChar;
        public ushort Reserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CommTimeouts
    {
        public uint ReadIntervalTimeout;
        public uint ReadTotalTimeoutMultiplier;
        public uint ReadTotalTimeoutConstant;
        public uint WriteTotalTimeoutMultiplier;
        public uint WriteTotalTimeoutConstant;
    }

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WriteFile(SafeFileHandle handle, byte* buffer, uint count, uint* written, NativeOverlapped* overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReadFile(SafeFileHandle handle, byte* buffer, uint count, uint* read, NativeOverlapped* overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetOverlappedResult(SafeFileHandle handle, NativeOverlapped* overlapped, uint* transferred, [MarshalAs(UnmanagedType.Bool)] bool wait);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CancelIoEx(SafeFileHandle handle, NativeOverlapped* overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCommState(SafeFileHandle handle, Dcb* dcb);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetCommState(SafeFileHandle handle, Dcb* dcb);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetCommTimeouts(SafeFileHandle handle, CommTimeouts* timeouts);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupComm(SafeFileHandle handle, uint inQueue, uint outQueue);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PurgeComm(SafeFileHandle handle, uint flags);
}
