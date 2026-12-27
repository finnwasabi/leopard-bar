using System.Diagnostics;
using System.Text;

namespace LeopardBar.Sources.Dsx;

/// <summary>
/// Reads controllers from DSX 3.2.0.11 and later, which replaced <c>DSX_Pipe</c> with an engine pipe whose protocol is not
/// documented. DSX ships <c>Console\DSX_Console.com</c> next to <c>DSX.exe</c>; its <c>list devices --json</c> is read
/// only. Only that one command line is ever run. A run costs about 1.4 s of CPU (.NET start up), so the hub calls this
/// once a minute at most, and only while DSX (its window or its tray engine) is running.
/// </summary>
public static class DsxConsoleClient
{
    private const string Arguments = "list devices --json --no-color --silent --timeout 5";

    private static string? _lastConsole;

    /// <summary>
    /// Path of DSX_Console while DSX runs, or null when DSX is not running or has no console. DSX runs either with its window
    /// (<c>DSX.exe</c>, the console sits next to it) or, after sign in or with the window closed, only as its tray engine
    /// (<c>DSX.Engine.*</c> under the user's local app data, nowhere near the console). The console answers in both cases, so
    /// with only the engine running the path comes from the last <c>DSX.exe</c> seen, else from DSX's uninstall entry.
    /// </summary>
    public static string? FindConsole()
    {
        Process[] running = Process.GetProcesses();
        try
        {
            bool engine = false;
            foreach (Process p in running)
            {
                string name = p.ProcessName;
                if (name.StartsWith("DSX.Engine", StringComparison.OrdinalIgnoreCase))
                {
                    engine = true;
                    continue;
                }

                if (!name.Equals("DSX", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string? exe;
                try
                {
                    exe = p.MainModule?.FileName;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    continue;
                }

                if (ConsoleIn(Path.GetDirectoryName(exe)) is { } console)
                {
                    return _lastConsole = console;
                }
            }

            if (!engine)
            {
                return null;
            }

            if (_lastConsole is { } last && File.Exists(last))
            {
                return last;
            }

            return _lastConsole = FromInstallLocation();
        }
        finally
        {
            foreach (Process p in running)
            {
                p.Dispose();
            }
        }
    }

    private static string? ConsoleIn(string? dir) =>
        dir is not null && Path.Combine(dir, "Console", "DSX_Console.com") is var console && File.Exists(console) ? console : null;

    /// <summary>
    /// DSX's install folder from its uninstall entry. The Steam install keeps the app one folder down (for example
    /// <c>Main_v3_Beta</c>), so the folders right under it are tried too.
    /// </summary>
    private static string? FromInstallLocation()
    {
        string[] roots = [@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"];
        foreach (Microsoft.Win32.RegistryKey hive in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
        {
            foreach (string root in roots)
            {
                try
                {
                    using Microsoft.Win32.RegistryKey? uninstall = hive.OpenSubKey(root);
                    if (uninstall is null)
                    {
                        continue;
                    }

                    foreach (string sub in uninstall.GetSubKeyNames())
                    {
                        using Microsoft.Win32.RegistryKey? app = uninstall.OpenSubKey(sub);
                        if (app?.GetValue("DisplayName") is not "DSX" || app.GetValue("InstallLocation") is not string dir || !Directory.Exists(dir))
                        {
                            continue;
                        }

                        if (ConsoleIn(dir) is { } direct)
                        {
                            return direct;
                        }

                        foreach (string child in Directory.EnumerateDirectories(dir))
                        {
                            if (ConsoleIn(child) is { } nested)
                            {
                                return nested;
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
                {
                    // An unreadable key or folder: try the next place.
                }
            }
        }

        return null;
    }

    /// <summary>Runs the console once. Returns its JSON output, or null when DSX answered "offline" (exit code 3).</summary>
    public static async Task<string?> ListDevicesJsonAsync(string consolePath, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(consolePath, Arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(consolePath)!,
        };
        using Process p = Process.Start(psi) ?? throw new InvalidOperationException("DSX_Console did not start.");
        try
        {
            p.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // It may already have exited.
        }

        Task<string> output = p.StandardOutput.ReadToEndAsync(ct);
        Task<string> errors = p.StandardError.ReadToEndAsync(ct);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await p.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Our deadline or the hub stopping: either way the console must not outlive the request.
            try
            {
                p.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Already exited.
            }

            if (ct.IsCancellationRequested)
            {
                throw;
            }

            throw new TimeoutException("DSX_Console did not answer within 10 s.");
        }

        string json = await output.ConfigureAwait(false);
        _ = await errors.ConfigureAwait(false);
        return p.ExitCode switch
        {
            0 => json,
            3 => null,
            _ => throw new IOException($"DSX_Console exited with code {p.ExitCode}."),
        };
    }
}
