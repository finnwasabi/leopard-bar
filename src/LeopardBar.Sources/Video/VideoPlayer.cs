using System.Diagnostics;
using System.Runtime.InteropServices;
using LeopardBar.Core.Themes;

namespace LeopardBar.Sources.Video;

/// <summary>
/// Looping video decoder for theme backgrounds, on Media Foundation's Source Reader (part of Windows, no codec pack).
/// <list type="bullet">
/// <item>Hardware decode: a D3D11 device manager is handed to the reader with hardware transforms enabled, so H.264 is
/// decoded by the GPU's video engine (DXVA); the reader's video processor converts to 32-bit RGB. If that fails the
/// reader is created again without the device (software decode).</item>
/// <item>Decode to the drawn size: the renderer asks for the pixel size the video covers on the canvas
/// (<see cref="RequestSize"/>), and the reader's video processor scales to it (on the GPU when decoding there), so a
/// 4488x1080 background is never copied out at full size only to be shrunk again on the CPU.</item>
/// <item>A decode thread paces frames by their timestamps, drops frames above <c>maxFps</c>, copies the newest frame into
/// a back buffer and swaps it with the front buffer; the renderer reads the front buffer under a lock. The buffers are
/// native memory, freed as soon as the player is disposed (not when a full garbage collection happens to run).</item>
/// <item>COM is called through raw vtable slots (no runtime marshalling), which keeps the agent NativeAOT clean.</item>
/// </list>
/// </summary>
public sealed unsafe partial class VideoPlayer : IVideoFrames
{
    private const uint MfVersion = 0x00020070;
    private const uint FirstVideoStream = 0xFFFFFFFC;
    private const uint AllStreams = 0xFFFFFFFE;
    private const uint EndOfStream = 0x2;
    private const uint MediaTypeChanged = 0x20;
    private const uint StreamError = 0x1;

    /// <summary>How long the decoder waits for the renderer's first size request before decoding at the native size.</summary>
    private static readonly TimeSpan FirstRequestWait = TimeSpan.FromMilliseconds(250);

    private static readonly Guid MtMajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid MtSubtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid MtFrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid MtPixelAspectRatio = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    private static readonly Guid MediaTypeVideo = new("73646976-0000-0010-8000-00AA00389B71");
    private static readonly Guid VideoFormatRgb32 = new("00000016-0000-0010-8000-00AA00389B71");
    private static readonly Guid ReaderAdvancedVideoProcessing = new("0f81da2c-b537-4672-a8b2-a681b17307a3");
    private static readonly Guid ReaderD3DManager = new("ec822da2-e1e9-4b29-a0d8-563c719f5269");
    private static readonly Guid ReadWriteHardwareTransforms = new("a634a91c-822b-41b9-a494-4de4643612b0");
    private static readonly Guid Iid2DBuffer = new("7DC9D5F9-9ED9-44ec-9BBF-0600BB589FBB");
    private static readonly Guid IidMultithread = new("9B7E4E00-342C-4106-A19F-4F2704F689F0");

    private static int _started;
    private static long _bufferBytes;

    private readonly string _path;
    private readonly bool _preferHardware;
    private readonly long _minFrameTicks;
    private readonly object _gate = new();
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly ManualResetEventSlim _sizeRequested = new(false);
    private volatile bool _stop;
    private bool _disposed;
    private Frame _front;
    private Frame _back;

    /// <summary>Size the reader currently outputs (written by the decode thread).</summary>
    private int _outWidth;
    private int _outHeight;
    private int _nativeWidth;
    private int _nativeHeight;
    private long _requested;
    private long _applied;
    private bool _scaleFailed;
    private long _version;

    /// <summary>Size of the file the reader has open: the original, or a scaled copy (VideoPlayer.Transcode.cs).</summary>
    private int _fileWidth;
    private int _fileHeight;
    private readonly int _maxFps;
    private readonly Stopwatch _requestSince = Stopwatch.StartNew();
    private string? _copyPath;
    private string? _copyFor;
    private string? _copyChecked;
    private Thread? _copyThread;
    private volatile bool _copyFailed;

    private struct Frame
    {
        public byte* Pixels;
        public long Capacity;
        public int Width;
        public int Height;
    }

    /// <summary>Set in stepped mode: one sample is decoded per <see cref="Step"/>, without pacing or dropping.</summary>
    private readonly AutoResetEvent? _step;

    private VideoPlayer(string path, bool preferHardware, int maxFps, bool stepped)
    {
        _path = path;
        _preferHardware = preferHardware;
        _maxFps = Math.Clamp(maxFps, 1, 60);
        _minFrameTicks = TimeSpan.TicksPerSecond / _maxFps;
        _step = stepped ? new AutoResetEvent(false) : null;
        _thread = new Thread(Run) { IsBackground = true, Name = "video-decode", Priority = ThreadPriority.BelowNormal };
    }

    /// <summary>Called once per player with a note worth logging (the reader refused to scale, for example).</summary>
    public static Action<string>? Log { get; set; }

    /// <summary>"hardware" or "software" once the reader is open; null before, "failed: ..." on error.</summary>
    public string? Mode { get; private set; }

    /// <summary>Size of the newest decoded frame.</summary>
    public int Width
    {
        get
        {
            lock (_gate)
            {
                return _front.Width;
            }
        }
    }

    public int Height
    {
        get
        {
            lock (_gate)
            {
                return _front.Height;
            }
        }
    }

    public int NativeWidth => Volatile.Read(ref _nativeWidth);

    public int NativeHeight => Volatile.Read(ref _nativeHeight);

    public long Version => Interlocked.Read(ref _version);

    /// <summary>The size the newest request asks the decoder for (see <see cref="OutputSize"/>), native when none.</summary>
    public (int Width, int Height) RequestedOutput
    {
        get
        {
            long r = Interlocked.Read(ref _requested);
            return OutputSize((int)(r >> 32), (int)(r & 0xFFFFFFFF), NativeWidth, NativeHeight);
        }
    }

    /// <summary>Bytes held by the frame buffers of every open player (for the agent's memory breakdown).</summary>
    public static long BufferBytes => Interlocked.Read(ref _bufferBytes);

    /// <summary>Opens <paramref name="path"/> and starts decoding. Returns null when the file does not exist.</summary>
    /// <param name="stepped">For comparisons: decode one sample per <see cref="Step"/> call instead of playing in real time.</param>
    public static VideoPlayer? Open(string path, bool preferHardware = true, int maxFps = 30, bool stepped = false)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var player = new VideoPlayer(Path.GetFullPath(path), preferHardware, maxFps, stepped);
        player._thread.Start();
        return player;
    }

    /// <summary>Stepped mode only: lets the decoder read the next sample.</summary>
    public void Step() => _step?.Set();

    /// <summary>Blocks until the reader is open (or failed), at most <paramref name="timeout"/>.</summary>
    public bool WaitOpen(TimeSpan timeout) => _ready.Wait(timeout);

    public void RequestSize(int width, int height)
    {
        int w = Math.Max(0, width), h = Math.Max(0, height);
        long packed = ((long)w << 32) | (uint)h;
        if (Interlocked.Exchange(ref _requested, packed) != packed)
        {
            _sizeRequested.Set();
        }
    }

    /// <summary>
    /// The size the reader is asked for: <paramref name="width"/> by <paramref name="height"/> rounded to even numbers and
    /// never above the native size (the decoder only shrinks); 0 or a size within a pixel of the native size means native.
    /// </summary>
    public static (int Width, int Height) OutputSize(int width, int height, int nativeWidth, int nativeHeight)
    {
        if (width <= 0 || height <= 0 || nativeWidth <= 0 || nativeHeight <= 0
            || (width >= nativeWidth - 1 && height >= nativeHeight - 1))
        {
            return (nativeWidth, nativeHeight);
        }

        static int Even(int v, int max) => Math.Clamp((v + 1) & ~1, 2, max);
        return (Even(Math.Min(width, nativeWidth), nativeWidth), Even(Math.Min(height, nativeHeight), nativeHeight));
    }

    public bool UseLatest(VideoFrameAction draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        lock (_gate)
        {
            if (Interlocked.Read(ref _version) == 0 || _front.Pixels == null || _front.Width == 0)
            {
                return false;
            }

            draw((IntPtr)_front.Pixels, _front.Width, _front.Height, _front.Width * 4);
            return true;
        }
    }

    private void Run()
    {
        IntPtr reader = 0, device = 0, manager = 0;
        try
        {
            if (Interlocked.Exchange(ref _started, 1) == 0)
            {
                Check(MFStartup(MfVersion, 1), "MFStartup");
            }

            if (_preferHardware && TryCreateDevice(out device, out manager))
            {
                reader = TryOpen(_path, manager);
                Mode = reader != 0 ? "hardware" : null;
            }

            if (reader == 0)
            {
                Release(manager);
                Release(device);
                manager = device = 0;
                reader = TryOpen(_path, 0);
                Mode = reader != 0 ? "software" : "failed: Media Foundation cannot open the file";
            }

            _ready.Set();
            if (reader != 0)
            {
                Decode(ref reader, manager);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            Mode = "failed: " + ex.Message;
            _ready.Set();
        }
        finally
        {
            ReleaseReadback();
            Release(reader);
            Release(manager);
            Release(device);
        }
    }

    private IntPtr TryOpen(string path, IntPtr manager)
    {
        IntPtr attrs = 0, reader = 0;
        try
        {
            Check(MFCreateAttributes(out attrs, 3), "MFCreateAttributes");
            SetUInt32(attrs, ReaderAdvancedVideoProcessing, 1);
            if (manager != 0)
            {
                SetUnknown(attrs, ReaderD3DManager, manager);
                SetUInt32(attrs, ReadWriteHardwareTransforms, 1);
            }

            if (MFCreateSourceReaderFromURL(path, attrs, out reader) < 0 || reader == 0)
            {
                return 0;
            }

            Fn<uint, int, int>(reader, 4)(reader, AllStreams, 0);
            Fn<uint, int, int>(reader, 4)(reader, FirstVideoStream, 1);
            if (!SetOutputType(reader, 0, 0) || !ReadSize(reader))
            {
                return 0;
            }

            _fileWidth = _outWidth;
            _fileHeight = _outHeight;
            if (_nativeWidth == 0)
            {
                Volatile.Write(ref _nativeWidth, _outWidth);
                Volatile.Write(ref _nativeHeight, _outHeight);
            }
            IntPtr result = reader;
            reader = 0;
            return result;
        }
        finally
        {
            Release(attrs);
            Release(reader);
        }
    }

    /// <summary>Asks the reader for RGB32, at <paramref name="width"/> by <paramref name="height"/> when both are above 0.</summary>
    private static bool SetOutputType(IntPtr reader, int width, int height) => SetOutputType(reader, width, height, VideoFormatRgb32);

    private static bool SetOutputType(IntPtr reader, int width, int height, Guid subtype, uint[]? color = null)
    {
        IntPtr type = 0;
        try
        {
            Check(MFCreateMediaType(out type), "MFCreateMediaType");
            SetGuid(type, MtMajorType, MediaTypeVideo);
            SetGuid(type, MtSubtype, subtype);
            if (color is not null)
            {
                SetColor(type, color);
            }

            if (width > 0 && height > 0)
            {
                SetUInt64(type, MtFrameSize, ((ulong)(uint)width << 32) | (uint)height);
                SetUInt64(type, MtPixelAspectRatio, (1UL << 32) | 1);
            }

            return Fn<uint, IntPtr, IntPtr, int>(reader, 7)(reader, FirstVideoStream, 0, type) >= 0;
        }
        finally
        {
            Release(type);
        }
    }

    /// <summary>Reads the size the reader outputs now.</summary>
    private bool ReadSize(IntPtr reader)
    {
        IntPtr current = 0;
        try
        {
            if (Fn<uint, nint, int>(reader, 6)(reader, FirstVideoStream, (nint)(&current)) < 0 || current == 0)
            {
                return false;
            }

            ulong size;
            Guid key = MtFrameSize;
            if (Fn<nint, nint, int>(current, 8)(current, (nint)(&key), (nint)(&size)) < 0)
            {
                return false;
            }

            int w = (int)(size >> 32), h = (int)(size & 0xFFFFFFFF);
            if (w <= 0 || h <= 0 || w > 8192 || h > 8192)
            {
                return false;
            }

            _outWidth = w;
            _outHeight = h;
            return true;
        }
        finally
        {
            Release(current);
        }
    }

    /// <summary>Applies the newest size request, if it changed. Falls back to the native size (logged once) when refused.</summary>
    private void ApplyRequest(IntPtr reader)
    {
        long requested = Interlocked.Read(ref _requested);
        if (requested == _applied)
        {
            return;
        }

        if (requested != _applied && _applied != -1)
        {
            _requestSince.Restart();
        }

        _applied = requested;
        (int w, int h) = OutputSize((int)(requested >> 32), (int)(requested & 0xFFFFFFFF), _fileWidth, _fileHeight);
        if (w == _outWidth && h == _outHeight)
        {
            return;
        }

        bool native = w == _nativeWidth && h == _nativeHeight;
        if ((native ? SetOutputType(reader, 0, 0) : SetOutputType(reader, w, h)) && ReadSize(reader) && _outWidth == w && _outHeight == h)
        {
            return;
        }

        // Refused (or the reader picked another size): decode at the native size; the renderer scales as before.
        SetOutputType(reader, 0, 0);
        ReadSize(reader);
        if (!_scaleFailed)
        {
            _scaleFailed = true;
            Log?.Invoke($"video: {Path.GetFileName(_path)} cannot be decoded at {w}x{h} ({Mode}); decoding at {_outWidth}x{_outHeight} instead");
        }
    }

    private void Decode(ref IntPtr reader, IntPtr manager)
    {
        // The renderer asks for its size on the first frame it draws; waiting a moment for that saves decoding (and
        // allocating) the first frames at the native size.
        _sizeRequested.Wait(FirstRequestWait);
        var clock = Stopwatch.StartNew();
        long loopStartTicks = 0;
        long firstTs = -1;
        long lastShownTs = long.MinValue;
        while (!_stop)
        {
            if (_step is not null && !_step.WaitOne(TimeSpan.FromMilliseconds(200)))
            {
                continue;
            }

            if (UpdateCopy(ref reader, manager))
            {
                firstTs = -1;
                lastShownTs = long.MinValue;
            }

            ApplyRequest(reader);
            uint stream, flags;
            long ts;
            IntPtr sample = 0;
            int hr = Fn<uint, uint, nint, nint, nint, nint, int>(reader, 9)(reader, FirstVideoStream, 0, (nint)(&stream), (nint)(&flags), (nint)(&ts), (nint)(&sample));
            try
            {
                if (hr < 0 || (flags & StreamError) != 0)
                {
                    Mode = $"failed: ReadSample 0x{hr:X8}";
                    return;
                }

                if ((flags & MediaTypeChanged) != 0 && !ReadSize(reader))
                {
                    Mode = "failed: unsupported frame size";
                    return;
                }

                if ((flags & EndOfStream) != 0)
                {
                    // Loop: seek to the start and restart the playback clock.
                    var pos = new PropVariant { Type = 20 /* VT_I8 */, Value = 0 };
                    Guid timeFormat = Guid.Empty;
                    Fn<nint, nint, int>(reader, 8)(reader, (nint)(&timeFormat), (nint)(&pos));
                    firstTs = -1;
                    lastShownTs = long.MinValue;
                    if (Interlocked.Read(ref _version) == 0)
                    {
                        Mode = "failed: no frames";
                        return;
                    }

                    // Stepped: the step was spent on the end of the file; read the first frame again for it.
                    _step?.Set();
                    continue;
                }

                if (sample == 0)
                {
                    if (_step is not null)
                    {
                        _step.Set();
                    }

                    continue;
                }

                if (_step is not null)
                {
                    CopySample(sample);
                    continue;
                }

                if (firstTs < 0)
                {
                    firstTs = ts;
                    loopStartTicks = clock.Elapsed.Ticks;
                }

                // Drop frames above the cap (60 fps sources at 30 fps).
                if (lastShownTs != long.MinValue && ts - lastShownTs < _minFrameTicks - (TimeSpan.TicksPerMillisecond * 2))
                {
                    continue;
                }

                long due = loopStartTicks + (ts - firstTs);
                long wait = due - clock.Elapsed.Ticks;
                if (wait > TimeSpan.TicksPerMillisecond)
                {
                    Thread.Sleep(TimeSpan.FromTicks(Math.Min(wait, TimeSpan.TicksPerSecond)));
                }
                else if (wait < -TimeSpan.TicksPerSecond / 2)
                {
                    // Far behind (system was busy or asleep): resync instead of racing.
                    loopStartTicks = clock.Elapsed.Ticks - (ts - firstTs);
                }

                if (CopySample(sample))
                {
                    lastShownTs = ts;
                }
            }
            finally
            {
                Release(sample);
            }
        }
    }

    /// <summary>Makes the back buffer exactly <paramref name="w"/> by <paramref name="h"/> (decode thread only).</summary>
    private void EnsureBack(int w, int h)
    {
        long bytes = (long)w * h * 4;
        if (_back.Capacity != bytes)
        {
            if (_back.Pixels != null)
            {
                NativeMemory.Free(_back.Pixels);
                Interlocked.Add(ref _bufferBytes, -_back.Capacity);
            }

            _back.Pixels = (byte*)NativeMemory.Alloc((nuint)bytes);
            _back.Capacity = bytes;
            Interlocked.Add(ref _bufferBytes, bytes);
        }

        _back.Width = w;
        _back.Height = h;
    }

    private bool CopySample(IntPtr sample)
    {
        IntPtr buffer = 0, buffer2d = 0;
        try
        {
            if (Fn<nint, int>(sample, 41)(sample, (nint)(&buffer)) < 0 || buffer == 0)
            {
                return false;
            }

            int w = _outWidth, h = _outHeight, rowBytes = w * 4;
            EnsureBack(w, h);
            byte* dst = _back.Pixels;
            Guid iid = Iid2DBuffer;
            if (TryReadBack(buffer, w, h, dst))
            {
                // Copied through our own staging texture (VideoPlayer.Readback.cs).
            }
            else if (_d3dContext != 0 && !_readbackFailed)
            {
                return false; // a GPU frame from before a size change: drop it, as the 2D path below would
            }
            else if (Fn<nint, nint, int>(buffer, 0)(buffer, (nint)(&iid), (nint)(&buffer2d)) >= 0 && buffer2d != 0)
            {
                byte* scan0;
                int pitch;
                if (Fn<nint, nint, int>(buffer2d, 3)(buffer2d, (nint)(&scan0), (nint)(&pitch)) < 0)
                {
                    return false;
                }

                try
                {
                    // A sample decoded before an output size change can still arrive at the old, smaller size: copying
                    // the new size from it would read past the buffer. Drop such a frame instead.
                    // GetCurrentLength reports the contiguous size (width * height * 4), not pitch * height, for GPU
                    // buffers whose pitch is padded, so compare against the contiguous size of the expected frame.
                    uint current = 0;
                    if (Math.Abs(pitch) < rowBytes || Fn<nint, int>(buffer, 5)(buffer, (nint)(&current)) < 0 || current < (long)rowBytes * h)
                    {
                        return false;
                    }

                    for (int y = 0; y < h; y++)
                    {
                        Buffer.MemoryCopy(scan0 + ((long)y * pitch), dst + ((long)y * rowBytes), rowBytes, rowBytes);
                    }
                }
                finally
                {
                    Fn<int>(buffer2d, 4)(buffer2d);
                }
            }
            else
            {
                byte* data;
                uint max, length;
                if (Fn<nint, nint, nint, int>(buffer, 3)(buffer, (nint)(&data), (nint)(&max), (nint)(&length)) < 0)
                {
                    return false;
                }

                try
                {
                    long bytes = Math.Min(length, (uint)(rowBytes * h));
                    Buffer.MemoryCopy(data, dst, _back.Capacity, bytes);
                }
                finally
                {
                    Fn<int>(buffer, 4)(buffer);
                }
            }

            lock (_gate)
            {
                (_front, _back) = (_back, _front);
                Interlocked.Increment(ref _version);
            }

            return true;
        }
        finally
        {
            Release(buffer2d);
            Release(buffer);
        }
    }

    private static bool TryCreateDevice(out IntPtr device, out IntPtr manager)
    {
        device = manager = 0;
        const int Hardware = 1;
        const uint VideoSupport = 0x800, BgraSupport = 0x20;
        if (D3D11CreateDevice(0, Hardware, 0, VideoSupport | BgraSupport, 0, 0, 7, out device, out _, out IntPtr context) < 0 || device == 0)
        {
            return false;
        }

        Release(context);
        IntPtr multithread = 0;
        Guid iid = IidMultithread;
        if (Fn<nint, nint, int>(device, 0)(device, (nint)(&iid), (nint)(&multithread)) >= 0 && multithread != 0)
        {
            Fn<int, int>(multithread, 5)(multithread, 1);
            Release(multithread);
        }

        if (MFCreateDXGIDeviceManager(out uint token, out manager) < 0 || manager == 0
            || Fn<IntPtr, uint, int>(manager, 7)(manager, device, token) < 0)
        {
            Release(manager);
            Release(device);
            device = manager = 0;
            return false;
        }

        return true;
    }

    private static void SetUInt32(IntPtr attrs, Guid key, uint value) => Check(Fn<nint, uint, int>(attrs, 21)(attrs, (nint)(&key), value), "SetUINT32");

    private static void SetUInt64(IntPtr attrs, Guid key, ulong value) => Check(Fn<nint, ulong, int>(attrs, 22)(attrs, (nint)(&key), value), "SetUINT64");

    private static void SetGuid(IntPtr attrs, Guid key, Guid value) => Check(Fn<nint, nint, int>(attrs, 24)(attrs, (nint)(&key), (nint)(&value)), "SetGUID");

    private static void SetUnknown(IntPtr attrs, Guid key, IntPtr value) => Check(Fn<nint, IntPtr, int>(attrs, 27)(attrs, (nint)(&key), value), "SetUnknown");

    private static void Check(int hr, string what)
    {
        if (hr < 0)
        {
            throw new InvalidOperationException($"{what} failed with 0x{hr:X8}.");
        }
    }

    private static void Release(IntPtr p)
    {
        if (p != 0)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(p, 2))(p);
        }
    }

    private static void* Slot(IntPtr obj, int index) => (*(void***)obj)[index];

    private static delegate* unmanaged[Stdcall]<IntPtr, TR> Fn<TR>(IntPtr o, int i) => (delegate* unmanaged[Stdcall]<IntPtr, TR>)Slot(o, i);

    private static delegate* unmanaged[Stdcall]<IntPtr, T1, TR> Fn<T1, TR>(IntPtr o, int i) => (delegate* unmanaged[Stdcall]<IntPtr, T1, TR>)Slot(o, i);

    private static delegate* unmanaged[Stdcall]<IntPtr, T1, T2, TR> Fn<T1, T2, TR>(IntPtr o, int i) => (delegate* unmanaged[Stdcall]<IntPtr, T1, T2, TR>)Slot(o, i);

    private static delegate* unmanaged[Stdcall]<IntPtr, T1, T2, T3, TR> Fn<T1, T2, T3, TR>(IntPtr o, int i) => (delegate* unmanaged[Stdcall]<IntPtr, T1, T2, T3, TR>)Slot(o, i);

    private static delegate* unmanaged[Stdcall]<IntPtr, T1, T2, T3, T4, T5, T6, TR> Fn<T1, T2, T3, T4, T5, T6, TR>(IntPtr o, int i) =>
        (delegate* unmanaged[Stdcall]<IntPtr, T1, T2, T3, T4, T5, T6, TR>)Slot(o, i);

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)]
        public ushort Type;

        [FieldOffset(8)]
        public long Value;
    }

    [LibraryImport("mfplat.dll")]
    private static partial int MFStartup(uint version, uint flags);

    [LibraryImport("mfplat.dll")]
    private static partial int MFCreateAttributes(out IntPtr attributes, uint initialSize);

    [LibraryImport("mfplat.dll")]
    private static partial int MFCreateMediaType(out IntPtr type);

    [LibraryImport("mfplat.dll")]
    private static partial int MFCreateDXGIDeviceManager(out uint resetToken, out IntPtr manager);

    [LibraryImport("mfreadwrite.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MFCreateSourceReaderFromURL(string url, IntPtr attributes, out IntPtr reader);

    [LibraryImport("d3d11.dll")]
    private static partial int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr featureLevels,
        uint featureLevelCount, uint sdkVersion, out IntPtr device, out int featureLevel, out IntPtr context);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stop = true;
        _sizeRequested.Set();
        bool exited = _thread.Join(TimeSpan.FromSeconds(3));
        if (!exited)
        {
            // The decode thread is stuck in Media Foundation: it may still write into the buffers, so they are left alone.
            Log?.Invoke($"video: decoder for {Path.GetFileName(_path)} did not stop within 3 s; its frame buffers are kept");
            return;
        }

        _ready.Dispose();
        _sizeRequested.Dispose();
        _step?.Dispose();
        lock (_gate)
        {
            foreach (Frame f in (ReadOnlySpan<Frame>)[_front, _back])
            {
                if (f.Pixels != null)
                {
                    NativeMemory.Free(f.Pixels);
                    Interlocked.Add(ref _bufferBytes, -f.Capacity);
                }
            }

            _front = default;
            _back = default;
            Interlocked.Exchange(ref _version, 0);
        }
    }
}
