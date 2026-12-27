using Microsoft.Win32;

namespace LeopardBar.App;

/// <summary>"Start with Windows": a per-user Run key value pointing at the agent next to this app. No admin rights needed.</summary>
public static class StartupEntry
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "LeopardBar";

    public static string AgentPath => Path.Combine(AppContext.BaseDirectory, "LeopardBar.Agent.exe");

    /// <summary>The command registered now, or null when the agent does not start with Windows.</summary>
    public static string? Current()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) as string;
    }

    public static void Set(bool enabled)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            key.SetValue(ValueName, $"\"{AgentPath}\"");
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
