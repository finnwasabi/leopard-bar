using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace LeopardBar.App;

public sealed partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // Last line of defence: an error a page did not expect is logged and the window stays open, so unsaved editor
        // work is not lost to a crash.
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            if (e.Exception is OutOfMemoryException)
            {
                return;
            }

            AppCrashLog.Write(e.Exception);
            e.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppCrashLog.Write(e.Exception);
            e.SetObserved();
        };

        // Same folder as the agent, so a scaled copy made by either is used by both.
        LeopardBar.Sources.Video.VideoPlayer.CacheDirectory = Path.Combine(LeopardBar.Sources.Themes.CloudThemeStore.CacheDirectory, "video");
        Appearance.Apply(this, AppPreferences.Load());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Closing the window ends the process: nothing of the app stays in memory (the agent keeps running).
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.MainWindow = new MainWindow();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
