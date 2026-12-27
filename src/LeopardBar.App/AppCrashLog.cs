using System.Globalization;

namespace LeopardBar.App;

/// <summary>Appends unexpected window app errors to <c>%LOCALAPPDATA%\LeopardBar\logs\app.log</c> (kept under 1 MB).</summary>
internal static class AppCrashLog
{
    private static readonly object Gate = new();

    public static void Write(Exception error)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LeopardBar", "logs");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "app.log");
            lock (Gate)
            {
                if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024)
                {
                    File.Move(path, path + ".1", overwrite: true);
                }

                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " unhandled " + error + Environment.NewLine);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nowhere to report it; keep the window alive anyway.
        }
    }
}
