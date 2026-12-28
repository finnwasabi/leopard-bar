using LeopardBar.Core.Ipc;
using LeopardBar.Core.Settings;
using LeopardBar.Core.State;
using Xunit;

namespace LeopardBar.Core.Tests;

public class SettingsTests
{
    [Fact]
    public void MissingKeysKeepDefaultsAndOldFilesLoad()
    {
        string dir = Path.Combine(Path.GetTempPath(), "lb-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "config.json");
            // An early file had only these keys.
            File.WriteAllText(path, """{ "brightness": 95, "maxFps": 60, "page": "theme", "theme": "1784513478000_Xp8G" }""");
            AgentSettings s = AgentSettings.Load(_ => { }, path);
            Assert.Equal("theme", s.Page);
            Assert.Equal("1784513478000_Xp8G", s.Theme);
            Assert.True(s.Battery);
            Assert.False(s.Processes);
            Assert.Equal("auto", s.AudioSource);
            Assert.Empty(s.IgnoredMediaApps);
            Assert.Empty(s.DeviceNames);
            Assert.Empty(s.HiddenDevices);
            Assert.Equal(15, s.LowBatteryPercent);
            Assert.False(s.NightDimming);
            Assert.True(s.SleepWithDisplays);

            s.NightDimming = true;
            s.SleepWithDisplays = false;
            s.DeviceNames["incott:522C"] = "Mouse";
            s.Save(path);
            AgentSettings again = AgentSettings.Load(_ => { }, path);
            Assert.True(again.NightDimming);
            Assert.False(again.SleepWithDisplays);
            Assert.Equal("Mouse", again.DeviceNames["incott:522C"]);
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void NormalizeClampsAndCleans()
    {
        var s = new AgentSettings
        {
            Brightness = 140,
            MaxFps = 0,
            NightStart = "7:5x",
            NightEnd = "6:30",
            HiddenDevices = ["a", "a", " "],
            DeviceNames = new() { ["x"] = " ", ["y"] = "Pad" },
            Page = " Theme ",
        }.Normalize();
        Assert.Equal(100, s.Brightness);
        Assert.Equal(1, s.MaxFps);
        Assert.Equal("23:00", s.NightStart);
        Assert.Equal("06:30", s.NightEnd);
        Assert.Equal(["a"], s.HiddenDevices);
        Assert.Equal(["y"], s.DeviceNames.Keys);
        Assert.Equal("theme", s.Page);
    }

    [Theory]
    [InlineData("23:00", "07:00", "23:30", true)]
    [InlineData("23:00", "07:00", "06:59", true)]
    [InlineData("23:00", "07:00", "07:00", false)]
    [InlineData("23:00", "07:00", "12:00", false)]
    [InlineData("13:00", "15:00", "14:00", true)]
    [InlineData("13:00", "15:00", "15:30", false)]
    [InlineData("10:00", "10:00", "10:00", false)]
    public void NightWindowWrapsPastMidnight(string start, string end, string now, bool night)
    {
        var s = new AgentSettings { NightDimming = true, NightStart = start, NightEnd = end, Brightness = 90, NightBrightness = 20 };
        Assert.True(AgentSettings.TryParseTime(now, out TimeSpan t));
        Assert.Equal(night, s.IsNight(t));
        Assert.Equal(night ? 20 : 90, s.BrightnessAt(t));
    }

    [Fact]
    public void NightOffUsesDayBrightness()
    {
        var s = new AgentSettings { NightDimming = false, Brightness = 70, NightBrightness = 10 };
        Assert.Equal(70, s.BrightnessAt(TimeSpan.FromHours(2)));
    }
}

public class IpcTests
{
    [Fact]
    public void RequestRoundTripsWithSettings()
    {
        var request = new IpcRequest { Id = 7, Command = IpcCommands.SetSettings, Settings = new AgentSettings { Brightness = 40, Theme = "abc" } };
        string line = IpcProtocol.Serialize(request);
        Assert.DoesNotContain('\n', line);
        IpcRequest? back = IpcProtocol.ParseRequest(line);
        Assert.NotNull(back);
        Assert.Equal(7, back.Id);
        Assert.Equal(IpcCommands.SetSettings, back.Command);
        Assert.Equal(40, back.Settings!.Brightness);
        Assert.Equal("abc", back.Settings.Theme);
    }

    [Fact]
    public void StatusEventRoundTrips()
    {
        var message = new IpcMessage
        {
            Event = "status",
            Status = new AgentStatus
            {
                Link = "Connected",
                Port = "COM3",
                Devices = [new DeviceInfo { Key = "k", Name = "Mouse", Percent = 12, UpdatedAt = DateTimeOffset.Parse("2026-11-24T10:00:00+07:00", System.Globalization.CultureInfo.InvariantCulture) }],
                Media = new MediaInfo { Title = "Ừ thì đường về nhà phượng vĩ", Playing = true },
            },
        };
        IpcMessage? back = IpcProtocol.ParseMessage(IpcProtocol.Serialize(message));
        Assert.NotNull(back);
        Assert.Equal("status", back.Event);
        Assert.Equal("COM3", back.Status!.Port);
        Assert.Equal(12, back.Status.Devices[0].Percent);
        Assert.Equal("Ừ thì đường về nhà phượng vĩ", back.Status.Media!.Title);
    }

    [Theory]
    [InlineData("Spotify.exe", "Spotify")]
    [InlineData("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App", "Apple Music")]
    [InlineData("Chrome", "Google Chrome (YouTube, YouTube Music)")]
    [InlineData("SomePublisher.CoolPlayer_abc123!App", "CoolPlayer")]
    [InlineData("foo.exe", "foo")]
    public void MediaAppNamesAreReadable(string appId, string name) => Assert.Equal(name, StatusMapper.MediaAppName(appId));

    [Theory]
    [InlineData("SONAR", "sonar")]
    [InlineData(" RustySteel ", "rustysteel")]
    [InlineData("windows", "windows")]
    [InlineData("nonsense", "auto")]
    public void AudioSourceIsNormalized(string value, string expected) =>
        Assert.Equal(expected, new AgentSettings { AudioSource = value }.Normalize().AudioSource);

    [Fact]
    public void SeededBatteryLevelSurvivesARestart()
    {
        // After an agent restart the Incott 8K mouse showed no level until it pushed a packet.
        var tracker = new LeopardBar.Core.Devices.BatteryTracker();
        DateTimeOffset readAt = DateTimeOffset.Parse("2026-11-24T15:29:59+07:00", System.Globalization.CultureInfo.InvariantCulture);
        tracker.Seed([new DeviceBattery { Key = "incott:522C", Name = "Incott mouse", Kind = PeripheralKind.Mouse, Percent = 70, UpdatedAt = readAt }]);
        IReadOnlyList<DeviceBattery> after = tracker.Update(
            [new LeopardBar.Core.Devices.BatteryHubDevice("incott:522C", "Incott mouse", "2.4 GHz receiver", "mouse", -1, string.Empty, false, true, true, 120)],
            readAt.AddMinutes(1));
        Assert.Single(after);
        Assert.Equal(70, after[0].Percent);
        Assert.Equal(readAt, after[0].UpdatedAt);
        Assert.True(after[0].Asleep);
    }

    [Fact]
    public void PanelStateAppliesRenamesAndHidesDevices()
    {
        var state = new AppState
        {
            Devices = new ValueList<DeviceBattery>(
            [
                new DeviceBattery { Key = "incott:522C", Name = "incott 8K wireless mouse", Percent = 76 },
                new DeviceBattery { Key = "phone", Name = "Phone Link", Percent = 80 },
            ]),
        };
        var settings = new AgentSettings { DeviceNames = new() { ["incott:522C"] = "Mouse" }, HiddenDevices = ["phone"] };

        AppState panel = StatusMapper.ForPanel(state, settings);
        Assert.Single(panel.Devices);
        Assert.Equal("Mouse", panel.Devices[0].Name);

        List<DeviceInfo> listed = StatusMapper.Devices(state.Devices, settings);
        Assert.Equal(2, listed.Count);
        Assert.Equal("incott 8K wireless mouse", listed[0].OriginalName);
        Assert.Equal("Mouse", listed[0].Name);
        Assert.True(listed[1].Hidden);

        // Nothing to apply: the same state object comes back (no extra allocation per frame).
        Assert.Same(state, StatusMapper.ForPanel(state, new AgentSettings()));
    }
}
