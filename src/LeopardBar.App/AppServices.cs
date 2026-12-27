using Avalonia.Controls;
using Avalonia.Media;
using LeopardBar.Core.Ipc;
using LeopardBar.Core.Settings;

namespace LeopardBar.App;

/// <summary>What every page shares: the agent connection and a way to change settings.</summary>
public sealed class AppServices : IDisposable
{
    public AgentClient Client { get; } = new();

    /// <summary>
    /// Applies <paramref name="change"/> to the agent's current settings and sends them. The agent saves the file and
    /// answers with the new status. Returns the error text, or null when it worked.
    /// </summary>
    public async Task<string?> ChangeSettingsAsync(Action<AgentSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (Client.LastStatus is not { } status || !Client.Connected)
        {
            return "The agent is not running, so the change was not saved. Start the agent and try again.";
        }

        AgentSettings next = status.Settings.Clone();
        change(next);
        try
        {
            await Client.RequestAsync(IpcCommands.SetSettings, next.Normalize()).ConfigureAwait(true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
        {
            return "Could not save: " + ex.Message;
        }
    }

    /// <summary>Sends a command without arguments. Returns null, or what went wrong.</summary>
    public async Task<string?> SendAsync(string command)
    {
        try
        {
            IpcMessage reply = await Client.RequestAsync(command).ConfigureAwait(true);
            return reply.Ok ? null : reply.Error;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
        {
            return "Could not reach the agent: " + ex.Message;
        }
    }

    /// <summary>Raised to open a library theme in the editor (the Edit button on a theme card).</summary>
    public event Action<string>? EditRequested;

    public void OpenInEditor(string themeId) => EditRequested?.Invoke(themeId);

    public void Dispose() => Client.Dispose();
}

/// <summary>A section of the window.</summary>
public interface IPage
{
    Control View { get; }

    /// <summary>True when the page keeps state from every status event even while hidden.</summary>
    bool WantsAllStatus => false;

    void OnStatus(AgentStatus status);

    void OnConnection(bool connected)
    {
    }

    void OnShown()
    {
    }

    void OnHidden()
    {
    }
}

internal static class Ui
{
    /// <summary>Brush for a color token in App.axaml, for the theme variant in use.</summary>
    public static IBrush Brush(Control anchor, string key) =>
        anchor.TryFindResource(key, anchor.ActualThemeVariant, out object? value) && value is Color color
            ? new SolidColorBrush(color)
            : Brushes.Gray;

    public static string Ago(DateTimeOffset when)
    {
        TimeSpan age = DateTimeOffset.Now - when;
        return age.TotalSeconds < 60 ? "just now"
            : age.TotalMinutes < 60 ? $"{(int)age.TotalMinutes} min ago"
            : age.TotalHours < 24 ? $"{(int)age.TotalHours} h ago"
            : when.LocalDateTime.ToString("d MMM HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    }
}
