using System.Text;
using LeopardBar.Core.Frames;
using LeopardBar.Core.Panel;
using LeopardBar.Core.Protocol;

namespace LeopardBar.Core.Tests;

internal sealed class FakeClock : IPanelClock
{
    public TimeSpan Now { get; set; }

    public void Sleep(TimeSpan duration) => Now += duration;
}

/// <summary>Records writes; replies come from <see cref="OnWrite"/>. An empty read advances the fake clock by the timeout.</summary>
internal sealed class FakePort(FakeClock clock) : IPortIO
{
    private readonly Queue<byte[]> _incoming = new();

    public List<byte[]> Writes { get; } = [];

    public bool Disposed { get; private set; }

    public Func<byte[], IEnumerable<byte[]>>? OnWrite { get; set; }

    public void Write(ReadOnlySpan<byte> data)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        byte[] copy = data.ToArray();
        Writes.Add(copy);
        foreach (byte[] reply in OnWrite?.Invoke(copy) ?? [])
        {
            _incoming.Enqueue(reply);
        }
    }

    public int Read(Span<byte> buffer, int timeoutMs)
    {
        if (_incoming.Count == 0)
        {
            clock.Now += TimeSpan.FromMilliseconds(Math.Max(1, timeoutMs));
            return 0;
        }

        byte[] next = _incoming.Dequeue();
        next.CopyTo(buffer);
        return next.Length;
    }

    public void Dispose() => Disposed = true;

    public static byte[] Reply(byte op, string json)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        int len = body.Length + 7;
        var frame = new List<byte> { 0x55, 0xAA, (byte)len, (byte)(len >> 8), op };
        frame.AddRange(body);
        ushort sum = Checksum.Sum16(frame.ToArray());
        frame.Add((byte)sum);
        frame.Add((byte)(sum >> 8));
        return [.. frame];
    }
}

internal sealed class ThrowingPort(FakeClock clock) : IPortIO
{
    private readonly FakePort _inner = new(clock);

    public bool FailWrites { get; set; }

    public bool Disposed => _inner.Disposed;

    public Func<byte[], IEnumerable<byte[]>>? OnWrite
    {
        get => _inner.OnWrite;
        set => _inner.OnWrite = value;
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        if (FailWrites)
        {
            throw new IOException("The device was removed.");
        }

        _inner.Write(data);
    }

    public int Read(Span<byte> buffer, int timeoutMs)
    {
        Thread.Sleep(Math.Min(timeoutMs, 20));
        return Disposed ? throw new ObjectDisposedException("port") : _inner.Read(buffer, 0);
    }

    public void Dispose() => _inner.Dispose();
}

public class PanelSessionTests
{
    private const string Info = """{"cmd":"info","data":{"width":1920,"height":462,"angle":270,"version":"3.2","model":"m","brightness":80}}""";

    private static (PanelSession Session, FakePort Port, FakeClock Clock) Connected(int? brightness = null)
    {
        var clock = new FakeClock();
        var port = new FakePort(clock);
        byte[] reply = FakePort.Reply(0x06, Info);

        // A stale ack is waiting from a previous session; the getInfo reply arrives split in two reads.
        port.OnWrite = w => w.Length == 8 && w[0] == 0xFF ? [FakePort.Reply(0x11, "\0")] : Op(w) == 0x06 ? [reply[..10], reply[10..]] : [];
        var session = new PanelSession(port, clock);
        session.Handshake(brightness);
        return (session, port, clock);
    }

    private static byte Op(byte[] write) => write.Length >= 7 && write[0] == 0x55 && write[1] == 0xAA ? write[4] : (byte)0;

    [Fact]
    public void Handshake_ClearsAsksInfoThenEntersLive_AcrossSplitReply()
    {
        (PanelSession session, FakePort port, FakeClock clock) = Connected();

        Assert.Equal(ImageFrame.Clear.ToArray(), port.Writes[0]);
        Assert.Equal((byte)PanelOp.GetInfo, Op(port.Writes[1]));
        Assert.Equal((byte)PanelOp.Live, Op(port.Writes[2]));
        Assert.Equal(3, port.Writes.Count);
        Assert.Equal((1920, 462, 270), (session.Info!.Width, session.Info.Height, session.Info.Angle));
        Assert.True(clock.Now >= TimeSpan.FromMilliseconds(300));
    }

    [Fact]
    public void Handshake_WithBrightness_SendsItBeforeLive()
    {
        (_, FakePort port, _) = Connected(brightness: 95);

        Assert.Equal((byte)PanelOp.Brightness, Op(port.Writes[2]));
        Assert.Equal(95, port.Writes[2][5]);
        Assert.Equal((byte)PanelOp.Live, Op(port.Writes[3]));
    }

    [Fact]
    public void Handshake_NoReply_TimesOut()
    {
        var clock = new FakeClock();
        var session = new PanelSession(new FakePort(clock), clock);

        var port = new FakePort(clock);
        var quiet = new PanelSession(port, clock);

        Assert.Throws<TimeoutException>(() => quiet.Handshake(null));
        Assert.True(clock.Now >= TimeSpan.FromSeconds(4));

        // getInfo is asked again about once a second while waiting (booting firmware may miss the first one).
        Assert.InRange(port.Writes.Count(w => w.Length >= 7 && w[0] == 0x55 && w[4] == 0x06), 4, 5);
        session.Dispose();
    }

    [Fact]
    public void Handshake_ReplyOnlyToSecondAsk_Connects()
    {
        var clock = new FakeClock();
        var port = new FakePort(clock);
        int asks = 0;
        port.OnWrite = w => w.Length >= 7 && w[0] == 0x55 && w[4] == 0x06 && ++asks == 2 ? [FakePort.Reply(0x06, Info)] : [];
        var session = new PanelSession(port, clock);

        PanelInfo info = session.Handshake(null);

        Assert.Equal(2, asks);
        Assert.Equal(1920, info.Width);
    }

    [Fact]
    public void SubmitFrame_NewerFrameReplacesUnwrittenOne()
    {
        (PanelSession session, FakePort port, _) = Connected();
        port.Writes.Clear();

        session.SubmitFrame([1]);
        session.SubmitFrame([2]);
        session.PumpOnce();

        Assert.Equal([[2]], port.Writes);
        PanelWriteStats stats = session.TakeStats();
        Assert.Equal((1, 1L, 1), (stats.Frames, stats.Bytes, stats.Replaced));
    }

    [Fact]
    public void PumpOnce_SendsKeepaliveOnlyWhenDue()
    {
        (PanelSession session, FakePort port, FakeClock clock) = Connected();
        port.Writes.Clear();

        clock.Now += TimeSpan.FromSeconds(1.0);
        Assert.Equal(0, session.PumpOnce());
        clock.Now += TimeSpan.FromSeconds(0.6);
        Assert.Equal(1, session.PumpOnce());
        Assert.Equal((byte)PanelOp.Live, Op(port.Writes[^1]));
        Assert.Equal(TimeSpan.FromSeconds(1.5), session.UntilKeepalive());
    }

    [Fact]
    public void Brightness_LeavesLiveSetsReentersAndRepaintsLastFrame()
    {
        (PanelSession session, FakePort port, _) = Connected();
        session.SubmitFrame([7, 7]);
        session.PumpOnce();
        port.Writes.Clear();

        session.RequestBrightness(40);
        session.PumpOnce();

        Assert.Equal(ImageFrame.Clear.ToArray(), port.Writes[0]);
        Assert.Equal((byte)PanelOp.Brightness, Op(port.Writes[1]));
        Assert.Equal(40, port.Writes[1][5]);
        Assert.Equal((byte)PanelOp.Live, Op(port.Writes[2]));
        Assert.Equal([7, 7], port.Writes[3]);
    }

    [Fact]
    public void SubmitFrame_AfterDispose_IsIgnored()
    {
        // Regression: unplugging the panel disposed the session while the frame loop still held it, and the
        // ObjectDisposedException from SubmitFrame killed the agent.
        (PanelSession session, FakePort port, _) = Connected();
        session.Dispose();
        int writes = port.Writes.Count;

        session.SubmitFrame([1, 2, 3]);
        session.RequestBrightness(50);
        session.PumpOnce();

        Assert.Equal(writes, port.Writes.Count);
    }

    [Fact]
    public void Close_AfterFault_StillDisposesPort()
    {
        var clock = new FakeClock();
        var port = new ThrowingPort(clock);
        var session = new PanelSession(port, clock, new PanelSessionOptions { Keepalive = TimeSpan.FromMilliseconds(1) });
        Exception? fault = null;
        using var faulted = new ManualResetEventSlim();
        session.Faulted += ex =>
        {
            fault = ex;
            faulted.Set();
        };
        port.FailWrites = false;
        port.OnWrite = w => w.Length >= 7 && w[0] == 0x55 && w[4] == 0x06
            ? [FakePort.Reply(0x06, Info)]
            : [];
        session.Handshake(null);
        port.FailWrites = true;

        session.Start();
        session.SubmitFrame([9]);
        Assert.True(faulted.Wait(TimeSpan.FromSeconds(5)));
        session.Close(sendClear: true);

        Assert.IsType<IOException>(fault);
        Assert.True(port.Disposed);
    }

    [Fact]
    public void Close_SendsClearAndDisposesPort()
    {
        (PanelSession session, FakePort port, _) = Connected();

        session.Close(sendClear: true);

        Assert.Equal(ImageFrame.Clear.ToArray(), port.Writes[^1]);
        Assert.True(port.Disposed);
    }
}

public class FrameSchedulerTests
{
    [Fact]
    public void Static_DrawsOnlyWhenDirty()
    {
        var s = new FrameScheduler();
        var t = TimeSpan.FromSeconds(1);

        Assert.True(s.ShouldRender(t));
        s.OnRendered(t);
        Assert.Null(s.NextDeadline(t + TimeSpan.FromSeconds(10)));
        s.MarkDirty();
        Assert.Equal(t, s.NextDeadline(t));
    }

    [Fact]
    public void Playing_FollowsFixedGridWithoutDrift()
    {
        var s = new FrameScheduler { Activity = ScreenActivity.Playing };
        TimeSpan t = TimeSpan.Zero;
        s.OnRendered(t);
        var period = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 30);

        // Render slightly late each time; deadlines stay on the grid.
        for (int i = 1; i <= 30; i++)
        {
            TimeSpan due = s.NextDeadline(t)!.Value;
            Assert.Equal(period * i, due);
            t = due + TimeSpan.FromMilliseconds(2);
            Assert.True(s.ShouldRender(t));
            s.OnRendered(t);
        }
    }

    [Fact]
    public void MaxFps_CapsActivityRate()
    {
        Assert.Equal(20, new FrameScheduler(maxFps: 20) { Activity = ScreenActivity.Full }.TargetFps);
    }
}

public class FrameBudgetTests
{
    [Fact]
    public void Oversized_LowersQualityAndAsksReencode()
    {
        var b = new FrameBudget(maxBytes: 100_000, startQuality: 90);

        // 10 % over: step = ceil(0.1 * 90) = 9.
        Assert.False(b.Accept(110_000));
        Assert.Equal(81, b.Quality);

        // 50 % over would step 41; the floor holds.
        Assert.False(b.Accept(150_000));
        Assert.Equal(b.MinQuality, b.Quality);
    }

    [Fact]
    public void SmallFrames_RaiseQualityOneStepUpToMax()
    {
        var b = new FrameBudget(maxBytes: 100_000, maxQuality: 92, startQuality: 90);

        Assert.True(b.Accept(10_000));
        Assert.True(b.Accept(10_000));
        Assert.True(b.Accept(10_000));
        Assert.Equal(92, b.Quality);
    }

    [Fact]
    public void AtFloor_AcceptsOversizedFrame()
    {
        var b = new FrameBudget(maxBytes: 100, minQuality: 60, startQuality: 60);

        Assert.True(b.Accept(1_000_000));
    }
}
