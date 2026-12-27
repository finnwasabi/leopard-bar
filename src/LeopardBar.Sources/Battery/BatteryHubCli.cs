using System.Diagnostics;

namespace LeopardBar.Sources.Battery;

/// <summary>
/// For <c>lbprobe battery</c>: runs the installed BatteryHub with <c>--json</c> once.
/// A single run cannot keep HID handles open, so devices that only push status (Incott 8K receiver) often read as asleep.
/// The agent uses battery-core.dll instead.
/// </summary>
public static class BatteryHubCli
{
    public static readonly string DefaultPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", "BatteryHub", "BatteryHub.exe");

    public static async Task<string?> RunJsonAsync(string? exePath = null, CancellationToken ct = default)
    {
        string exe = exePath ?? DefaultPath;
        if (!File.Exists(exe))
        {
            return null;
        }

        var psi = new ProcessStartInfo(exe, "--json")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        using Process p = Process.Start(psi) ?? throw new InvalidOperationException("BatteryHub did not start.");
        string output = await p.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
        await p.WaitForExitAsync(ct).ConfigureAwait(false);
        return output.Trim();
    }
}
