using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LeopardBar.Core.Ipc;

namespace LeopardBar.App.Pages;

/// <summary>
/// One row per device. Rows are kept and updated in place (not rebuilt) so typing a name is never interrupted by the
/// status events that arrive every half second.
/// </summary>
public sealed partial class DevicesPage : UserControl, IPage
{
    private readonly AppServices _app;
    private readonly Dictionary<string, DeviceRow> _rows = new(StringComparer.Ordinal);
    private bool _updating;

    public DevicesPage(AppServices app)
    {
        _app = app;
        InitializeComponent();
        LowBattery.ValueChanged += async (_, e) =>
        {
            if (_updating || e.NewValue is not decimal value)
            {
                return;
            }

            Report(await _app.ChangeSettingsAsync(s => s.LowBatteryPercent = (int)value));
        };
    }

    public Control View => this;

    public void OnConnection(bool connected)
    {
        if (!connected)
        {
            Empty.IsVisible = true;
            Empty.Text = "The agent is not running. Start it from the Panel page.";
        }
    }

    public void OnStatus(AgentStatus status)
    {
        _updating = true;
        try
        {
            if (!LowBattery.IsKeyboardFocusWithin)
            {
                LowBattery.Value = status.Settings.LowBatteryPercent;
            }

            Empty.IsVisible = status.Devices.Count == 0;
            Empty.Text = "No wireless devices found yet. Batteries are read every 30 seconds; turn a device on and wait a moment.";
            var keys = new HashSet<string>(status.Devices.Select(d => d.Key), StringComparer.Ordinal);
            foreach (string gone in _rows.Keys.Where(k => !keys.Contains(k)).ToList())
            {
                List.Children.Remove(_rows[gone].View);
                _rows.Remove(gone);
            }

            foreach (DeviceInfo device in status.Devices)
            {
                if (!_rows.TryGetValue(device.Key, out DeviceRow? row))
                {
                    row = new DeviceRow(this, device.Key);
                    _rows[device.Key] = row;
                    List.Children.Add(row.View);
                }

                row.Update(device, status.Settings.LowBatteryPercent);
            }
        }
        finally
        {
            _updating = false;
        }
    }

    private async Task RenameAsync(string key, string original, string text)
    {
        string name = text.Trim();
        Report(await _app.ChangeSettingsAsync(s =>
        {
            if (name.Length == 0 || name == original)
            {
                s.DeviceNames.Remove(key);
            }
            else
            {
                s.DeviceNames[key] = name;
            }
        }));
    }

    private async Task SetShownAsync(string key, bool shown)
    {
        Report(await _app.ChangeSettingsAsync(s =>
        {
            s.HiddenDevices.Remove(key);
            if (!shown)
            {
                s.HiddenDevices.Add(key);
            }
        }));
    }

    private void Report(string? error) => ErrorText.Text = error;

    private static string KindLabel(string kind) => kind switch
    {
        "Mouse" => "Mouse",
        "Keyboard" => "Keyboard",
        "Headset" => "Headset",
        "Gamepad" => "Controller",
        "Phone" => "Phone",
        "Speaker" => "Speaker",
        _ => "Device",
    };

    private sealed class DeviceRow
    {
        private readonly DevicesPage _page;
        private readonly string _key;
        private readonly TextBox _name = new() { Width = 260, AcceptsReturn = false };
        private readonly TextBlock _kind = new() { Classes = { "muted", "small" } };
        private readonly TextBlock _percent = new() { Classes = { "big" }, Width = 80, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _state = new() { Classes = { "muted", "small" }, TextWrapping = TextWrapping.Wrap };
        private readonly CheckBox _shown = new() { Content = "Show on panel", VerticalAlignment = VerticalAlignment.Center };
        private string _original = string.Empty;
        private string _committed = string.Empty;
        private bool _setting;

        public DeviceRow(DevicesPage page, string key)
        {
            _page = page;
            _key = key;
            var info = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(_name);
            info.Children.Add(_kind);
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(_shown);
            right.Children.Add(_percent);
            var middle = new Border { Child = _state, Margin = new Thickness(24, 0), VerticalAlignment = VerticalAlignment.Center };
            var dock = new DockPanel();
            DockPanel.SetDock(info, Dock.Left);
            DockPanel.SetDock(right, Dock.Right);
            dock.Children.Add(info);
            dock.Children.Add(right);
            dock.Children.Add(middle);
            View = new Border { Classes = { "card" }, Padding = new Thickness(18, 14), Margin = new Thickness(0, 0, 0, 10), Child = dock };

            _name.LostFocus += async (_, _) => await CommitAsync();
            _name.KeyDown += async (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    await CommitAsync();
                }
                else if (e.Key == Key.Escape)
                {
                    _name.Text = _committed;
                }
            };
            _shown.IsCheckedChanged += async (_, _) =>
            {
                if (!_setting)
                {
                    await _page.SetShownAsync(_key, _shown.IsChecked == true);
                }
            };
        }

        public Control View { get; }

        public void Update(DeviceInfo d, int lowAt)
        {
            _setting = true;
            _original = d.OriginalName;
            _committed = d.Name;
            if (!_name.IsKeyboardFocusWithin)
            {
                _name.Text = d.Name;
            }

            _name.PlaceholderText = d.OriginalName;
            AutomationProperties.SetName(_name, $"Name of {d.OriginalName}");
            AutomationProperties.SetName(_shown, $"Show {d.Name} on the panel");
            _kind.Text = d.Name == d.OriginalName ? $"{KindLabel(d.Kind)}{Via(d)}" : $"{KindLabel(d.Kind)}, reports as {d.OriginalName}{Via(d)}";
            _shown.IsChecked = !d.Hidden;
            _percent.Text = d.Percent is int p ? $"{p}%" : "...";
            bool low = d.Percent is int q && q <= lowAt && !d.Charging;
            _percent.Foreground = Ui.Brush(_page, low ? "LbDanger" : "LbText");
            bool everRead = d.Percent is not null && d.UpdatedAt != default;
            _state.Text = d.Charging ? "Charging"
                : !everRead ? "Waiting for a first level. Move or click the device to wake it."
                : d.Asleep ? $"Asleep, last level read {Ui.Ago(d.UpdatedAt)}"
                : $"Read {Ui.Ago(d.UpdatedAt)}";
            View.Opacity = d.Hidden ? 0.6 : 1;
            _setting = false;
        }

        private static string Via(DeviceInfo d) => d.Source == "dsx" ? ", through DSX" : d.Via.Length > 0 ? $", {d.Via}" : string.Empty;

        private async Task CommitAsync()
        {
            string text = _name.Text ?? string.Empty;
            if (text.Trim() == _committed || (text.Trim().Length == 0 && _committed == _original))
            {
                return;
            }

            _committed = text.Trim().Length == 0 ? _original : text.Trim();
            await _page.RenameAsync(_key, _original, text);
        }
    }
}
