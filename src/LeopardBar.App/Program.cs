using Avalonia;

namespace LeopardBar.App;

internal static class Program
{
    /// <summary>Signalled by a second launch so the running window comes to the front.</summary>
    internal const string ActivateEventName = @"Local\LeopardBar.App.Activate";

    [STAThread]
    private static int Main(string[] args)
    {
        using var single = new Mutex(initiallyOwned: true, @"Local\LeopardBar.App", out bool created);
        if (!created)
        {
            // One window at a time: bring the open one forward and leave.
            if (EventWaitHandle.TryOpenExisting(ActivateEventName, out EventWaitHandle? activate))
            {
                using (activate)
                {
                    activate.Set();
                }
            }

            return 0;
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
