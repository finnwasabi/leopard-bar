using System.Runtime.InteropServices;

namespace LeopardBar.Sources.Platform;

/// <summary>
/// Waits with sub-millisecond precision using a high-resolution waitable timer
/// (<c>CREATE_WAITABLE_TIMER_HIGH_RESOLUTION</c>, Windows 10 1803+). <c>Thread.Sleep</c> rounds to the 15.6 ms system
/// tick, which caused the frame gap jitter. A wake event lets other threads cut a wait short.
/// </summary>
public sealed partial class HighResolutionWaiter : IDisposable
{
    private const uint CreateWaitableTimerHighResolution = 0x2;
    private const uint TimerAllAccess = 0x1F0003;
    private const uint Infinite = 0xFFFFFFFF;

    private readonly nint _timer;
    private readonly AutoResetEvent _wake = new(false);

    public HighResolutionWaiter()
    {
        _timer = CreateWaitableTimerExW(0, null, CreateWaitableTimerHighResolution, TimerAllAccess);
        if (_timer == 0)
        {
            throw new InvalidOperationException($"CreateWaitableTimerExW failed with {Marshal.GetLastPInvokeError()}.");
        }
    }

    /// <summary>Ends the current or next wait early.</summary>
    public void Wake() => _wake.Set();

    /// <summary>Waits for <paramref name="duration"/> (null: until <see cref="Wake"/>). Returns true when woken early.</summary>
    public bool Wait(TimeSpan? duration)
    {
        nint wake = _wake.SafeWaitHandle.DangerousGetHandle();
        if (duration is null)
        {
            _ = WaitForSingleObject(wake, Infinite);
            return true;
        }

        if (duration.Value <= TimeSpan.Zero)
        {
            return _wake.WaitOne(0);
        }

        long due = -duration.Value.Ticks;
        if (!SetWaitableTimer(_timer, ref due, 0, 0, 0, false))
        {
            throw new InvalidOperationException($"SetWaitableTimer failed with {Marshal.GetLastPInvokeError()}.");
        }

        nint[] handles = [_timer, wake];
        uint result = WaitForMultipleObjects(2, handles, false, Infinite);
        return result == 1;
    }

    public void Dispose()
    {
        _ = CloseHandle(_timer);
        _wake.Dispose();
    }

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWaitableTimerExW(nint attributes, string? name, uint flags, uint access);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWaitableTimer(nint timer, ref long dueTime, int period, nint completion, nint arg, [MarshalAs(UnmanagedType.Bool)] bool resume);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForMultipleObjects(uint count, [In] nint[] handles, [MarshalAs(UnmanagedType.Bool)] bool waitAll, uint milliseconds);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
