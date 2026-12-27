namespace LeopardBar.Core.Panel;

/// <summary>Byte transport to the panel. Implementations must allow one writer and one reader thread at the same time.</summary>
public interface IPortIO : IDisposable
{
    /// <summary>Writes the whole buffer in one call.</summary>
    void Write(ReadOnlySpan<byte> data);

    /// <summary>Reads what arrives within <paramref name="timeoutMs"/>; returns 0 on timeout.</summary>
    int Read(Span<byte> buffer, int timeoutMs);
}

/// <summary>Monotonic time source, injectable for tests.</summary>
public interface IPanelClock
{
    TimeSpan Now { get; }

    void Sleep(TimeSpan duration);
}

public sealed class SystemPanelClock : IPanelClock
{
    public static readonly SystemPanelClock Instance = new();

    private readonly long _start = System.Diagnostics.Stopwatch.GetTimestamp();

    public TimeSpan Now => System.Diagnostics.Stopwatch.GetElapsedTime(_start);

    public void Sleep(TimeSpan duration) => Thread.Sleep(duration);
}

public sealed record PanelSessionOptions
{
    /// <summary>Live mode keepalive period. The panel goes dark a few seconds after keepalives stop.</summary>
    public TimeSpan Keepalive { get; init; } = TimeSpan.FromSeconds(1.5);

    /// <summary>Wait after CLEAR before the next command.</summary>
    public TimeSpan ClearSettle { get; init; } = TimeSpan.FromMilliseconds(300);

    public TimeSpan InfoTimeout { get; init; } = TimeSpan.FromSeconds(4);

    /// <summary>Resend getInfo this often while waiting for the reply.</summary>
    public TimeSpan InfoRetry { get; init; } = TimeSpan.FromSeconds(1);
}
