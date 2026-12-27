using System.Diagnostics;
using LeopardBar.Core.Protocol;

namespace LeopardBar.Core.Panel;

/// <summary>Write-side counters, reset by <see cref="PanelSession.TakeStats"/>.</summary>
/// <param name="GapMs">Time between the ends of consecutive image writes: what the panel actually receives.</param>
public sealed record PanelWriteStats(int Frames, long Bytes, int Replaced, IReadOnlyList<double> WriteMs, IReadOnlyList<double> GapMs, long BytesRead);

/// <summary>
/// One connection to the panel.
/// <list type="bullet">
/// <item>Handshake: CLEAR, settle, getInfo (deadline), optional brightness, live mode.</item>
/// <item>Writer: brightness first, then the newest image (a newer frame replaces one not yet written), then keepalive when due.</item>
/// <item>Reader: drains and discards the panel's acks so input never piles up.</item>
/// <item>Any I/O error faults the session once; the owner reconnects with a new session.</item>
/// </list>
/// <see cref="PumpOnce"/> and <see cref="DrainOnce"/> hold all the logic so tests can drive them without threads.
/// </summary>
public sealed class PanelSession : IDisposable
{
    private readonly IPortIO _port;
    private readonly IPanelClock _clock;
    private readonly PanelSessionOptions _options;
    private readonly object _gate = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly List<double> _writeMs = [];
    private readonly List<double> _gapMs = [];
    private long _lastWriteEnd;
    private FrameBuffer? _pendingFrame;
    private FrameBuffer? _lastFrame;
    private int? _pendingBrightness;
    private TimeSpan _lastKeepalive;
    private int _frames;
    private long _bytes;
    private int _replaced;
    private long _bytesRead;
    private volatile bool _stopping;
    private bool _disposed;
    private int _closed;
    private int _faulted;
    private Thread? _writer;
    private Thread? _reader;

    public PanelSession(IPortIO port, IPanelClock clock, PanelSessionOptions? options = null)
    {
        _port = port ?? throw new ArgumentNullException(nameof(port));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _options = options ?? new PanelSessionOptions();
    }

    /// <summary>Raised once, from the writer or reader thread, when I/O fails.</summary>
    public event Action<Exception>? Faulted;

    public PanelInfo? Info { get; private set; }

    public bool IsFaulted => Volatile.Read(ref _faulted) != 0;

    /// <summary>Runs the handshake synchronously. Returns the panel info, or throws <see cref="TimeoutException"/>.</summary>
    public PanelInfo Handshake(int? brightness)
    {
        _port.Write(ImageFrame.Clear);
        _clock.Sleep(_options.ClearSettle);
        Span<byte> scratch = stackalloc byte[4096];
        for (int i = 0; i < 64 && _port.Read(scratch, 0) > 0; i++)
        {
            // Drop anything left over from a previous session (bounded in case the panel keeps sending).
        }

        // Right after a replug the firmware may still be booting and ignore the first request, so ask again
        // every InfoRetry until the deadline.
        _port.Write(ControlFrame.Build(PanelOp.GetInfo));
        var buffer = new List<byte>(1024);
        TimeSpan deadline = _clock.Now + _options.InfoTimeout;
        TimeSpan nextAsk = _clock.Now + _options.InfoRetry;
        PanelInfo? info = null;
        while (info is null && _clock.Now < deadline)
        {
            if (_clock.Now >= nextAsk)
            {
                _port.Write(ControlFrame.Build(PanelOp.GetInfo));
                nextAsk = _clock.Now + _options.InfoRetry;
            }

            int n = _port.Read(scratch, 100);
            if (n == 0)
            {
                continue;
            }

            buffer.AddRange(scratch[..n].ToArray());
            ReadOnlySpan<byte> rest = buffer.ToArray();
            while (PanelReply.TryTake(rest, out int consumed, out byte op, out string json))
            {
                if (op == (byte)PanelOp.GetInfo)
                {
                    info ??= PanelReply.ParseInfo(json);
                }

                rest = rest[consumed..];
            }

            buffer = [.. rest];
        }

        Info = info ?? throw new TimeoutException("The panel did not answer getInfo.");
        if (brightness is { } level)
        {
            // Not live yet, so the firmware accepts 0x03 directly. The value does not survive a power cycle.
            _port.Write(ControlFrame.Build(PanelOp.Brightness, [(byte)Math.Clamp(level, 0, 100)]));
        }

        _port.Write(ControlFrame.Build(PanelOp.Live));
        _lastKeepalive = _clock.Now;
        return Info;
    }

    /// <summary>Queues a complete image frame (already wrapped for the firmware). A frame not yet written is replaced.</summary>
    public void SubmitFrame(byte[] frame) => SubmitFrame(FrameBuffer.FromArray(frame));

    /// <summary>Queues a frame and takes ownership of it. A frame not yet written is replaced and returned to its pool.</summary>
    public void SubmitFrame(FrameBuffer frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        FrameBuffer? dropped;
        lock (_gate)
        {
            if (_disposed || _stopping)
            {
                // The session ended (unplug, fault, shutdown) while the frame loop still held it: drop the frame.
                dropped = frame;
            }
            else
            {
                dropped = _pendingFrame;
                if (dropped is not null)
                {
                    _replaced++;
                }

                _pendingFrame = frame;
                _signal.Set();
            }
        }

        dropped?.Pool?.Return(dropped);
    }

    /// <summary>Queues a brightness change (0 to 100). The writer leaves live mode, sets it, re-enters live and repaints.</summary>
    public void RequestBrightness(int level)
    {
        lock (_gate)
        {
            if (_disposed || _stopping)
            {
                return;
            }

            _pendingBrightness = Math.Clamp(level, 0, 100);
            _signal.Set();
        }
    }

    /// <summary>Time until the writer has work without a new signal (the next keepalive).</summary>
    public TimeSpan UntilKeepalive()
    {
        TimeSpan left = _lastKeepalive + _options.Keepalive - _clock.Now;
        return left < TimeSpan.Zero ? TimeSpan.Zero : left;
    }

    /// <summary>Writes everything that is due now. Returns the number of writes made.</summary>
    public int PumpOnce()
    {
        FrameBuffer? frame;
        int? brightness;
        lock (_gate)
        {
            frame = _pendingFrame;
            brightness = _pendingBrightness;
            _pendingFrame = null;
            _pendingBrightness = null;
        }

        int writes = 0;
        if (brightness is { } level)
        {
            _port.Write(ImageFrame.Clear);
            _clock.Sleep(_options.ClearSettle);
            _port.Write(ControlFrame.Build(PanelOp.Brightness, [(byte)level]));
            _port.Write(ControlFrame.Build(PanelOp.Live));
            _lastKeepalive = _clock.Now;
            writes += 3;
            frame ??= _lastFrame;
        }

        if (frame is not null)
        {
            long start = Stopwatch.GetTimestamp();
            _port.Write(frame.Span);
            long end = Stopwatch.GetTimestamp();
            double ms = Stopwatch.GetElapsedTime(start, end).TotalMilliseconds;
            lock (_gate)
            {
                _frames++;
                _bytes += frame.Length;
                _writeMs.Add(ms);
                if (_lastWriteEnd != 0)
                {
                    _gapMs.Add(Stopwatch.GetElapsedTime(_lastWriteEnd, end).TotalMilliseconds);
                }
            }

            _lastWriteEnd = end;

            if (!ReferenceEquals(_lastFrame, frame))
            {
                _lastFrame?.Pool?.Return(_lastFrame);
                _lastFrame = frame;
            }

            writes++;
        }

        if (_clock.Now - _lastKeepalive >= _options.Keepalive)
        {
            _port.Write(ControlFrame.Build(PanelOp.Live));
            _lastKeepalive = _clock.Now;
            writes++;
        }

        return writes;
    }

    /// <summary>Reads and discards input for up to <paramref name="timeoutMs"/>. Returns the bytes read.</summary>
    public int DrainOnce(int timeoutMs)
    {
        Span<byte> buffer = stackalloc byte[1024];
        int n = _port.Read(buffer, timeoutMs);
        if (n > 0)
        {
            Interlocked.Add(ref _bytesRead, n);
        }

        return n;
    }

    /// <summary>Starts the writer and reader threads.</summary>
    public void Start()
    {
        _writer = new Thread(WriterLoop) { IsBackground = true, Name = "panel-writer", Priority = ThreadPriority.AboveNormal };
        _reader = new Thread(ReaderLoop) { IsBackground = true, Name = "panel-reader", Priority = ThreadPriority.BelowNormal };
        _writer.Start();
        _reader.Start();
    }

    public PanelWriteStats TakeStats()
    {
        lock (_gate)
        {
            var stats = new PanelWriteStats(_frames, _bytes, _replaced, [.. _writeMs], [.. _gapMs], Interlocked.Exchange(ref _bytesRead, 0));
            _frames = 0;
            _bytes = 0;
            _replaced = 0;
            _writeMs.Clear();
            _gapMs.Clear();
            return stats;
        }
    }

    /// <summary>Stops the threads, optionally writes CLEAR, and closes the port. Safe to call more than once.</summary>
    public void Close(bool sendClear)
    {
        // A fault already sets _stopping, so closing is tracked separately: the port must still be disposed.
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        _stopping = true;
        SignalWriter();
        if (_writer is not null && _writer != Thread.CurrentThread)
        {
            _writer.Join(TimeSpan.FromSeconds(2));
        }
        if (sendClear && !IsFaulted)
        {
            try
            {
                _port.Write(ImageFrame.Clear);
            }
            catch (IOException)
            {
                // The panel is gone; nothing to clear.
            }
            catch (InvalidOperationException)
            {
                // Port already closed.
            }
        }

        _port.Dispose();
        if (_reader is not null && _reader != Thread.CurrentThread)
        {
            _reader.Join(TimeSpan.FromSeconds(2));
        }
    }

    public void Dispose()
    {
        Close(sendClear: false);
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _signal.Dispose();
        }
    }

    private void WriterLoop()
    {
        try
        {
            while (!_stopping)
            {
                _signal.WaitOne(UntilKeepalive());
                if (_stopping)
                {
                    break;
                }

                PumpOnce();
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException or OperationCanceledException or ObjectDisposedException)
        {
            Fault(ex);
        }
    }

    private void ReaderLoop()
    {
        try
        {
            while (!_stopping)
            {
                DrainOnce(200);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException or OperationCanceledException or ObjectDisposedException)
        {
            if (!_stopping)
            {
                Fault(ex);
            }
        }
    }

    private void SignalWriter()
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _signal.Set();
            }
        }
    }

    private void Fault(Exception ex)
    {
        if (Interlocked.Exchange(ref _faulted, 1) == 0)
        {
            _stopping = true;
            SignalWriter();
            Faulted?.Invoke(ex);
        }
    }
}
