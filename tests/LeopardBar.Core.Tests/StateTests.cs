using LeopardBar.Core.Devices;
using LeopardBar.Core.Sensors;
using LeopardBar.Core.State;

namespace LeopardBar.Core.Tests;

public class AidaMapperTests
{
    [Fact]
    public void Map_RealSnapshot_FillsCpuGpuRamAndSumsNetworkAdapters()
    {
        string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "aida-sensorvalues.txt"));

        SystemSnapshot s = AidaMapper.Map(AidaParser.Parse(text));

        Assert.Equal("aida", s.Source);
        Assert.Equal(32, s.CpuPercent);
        Assert.Equal(61, s.CpuTempC);
        Assert.Equal(55, s.GpuHotspotC);
        Assert.Equal(67.00, s.GpuPowerW);
        Assert.Equal(59, s.RamPercent);
        Assert.NotNull(s.NetDownKBps);
    }

    [Fact]
    public void Map_MissingIds_AreNull()
    {
        SystemSnapshot s = AidaMapper.Map([new AidaReading("sys", "SCPUUTI", "CPU Utilization", "12")]);

        Assert.Equal(12, s.CpuPercent);
        Assert.Null(s.GpuTempC);
        Assert.Null(s.NetDownKBps);
    }
}

public class BatteryTrackerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 23, 22, 0, 0, TimeSpan.FromHours(7));

    // Shape of BatteryHub --json output (one-shot run: the Incott mouse read as asleep).
    private const string AsleepPoll = """
        [{"key":"incott:522C","name":"Incott mouse","via":"2.4 GHz receiver","kind":"mouse","percent":-1,"level":"","detail":"","charging":false,"asleep":true,"connected":true,"millivolts":0,"graceSec":1800},
         {"key":"phonelink","name":"Phone","via":"Phone Link","kind":"phone","percent":77,"level":"","detail":"","charging":false,"asleep":false,"connected":true,"millivolts":0,"graceSec":0}]
        """;

    private const string AwakePoll = """
        [{"key":"incott:522C","name":"Incott mouse","via":"2.4 GHz receiver","kind":"mouse","percent":76,"level":"","detail":"","charging":false,"asleep":false,"connected":true,"millivolts":0,"graceSec":1800}]
        """;

    [Fact]
    public void SleepingDevice_KeepsLastKnownLevel()
    {
        var tracker = new BatteryTracker();

        tracker.Update(BatteryParser.Parse(AwakePoll), T0);
        IReadOnlyList<DeviceBattery> later = tracker.Update(BatteryParser.Parse(AsleepPoll), T0.AddMinutes(5));

        DeviceBattery mouse = later.Single(d => d.Key == "incott:522C");
        Assert.Equal(76, mouse.Percent);
        Assert.True(mouse.Asleep);
        Assert.Equal(T0, mouse.UpdatedAt);
        Assert.Equal(PeripheralKind.Mouse, mouse.Kind);
        Assert.Equal(77, later.Single(d => d.Key == "phonelink").Percent);
    }

    [Fact]
    public void MissingDevice_DropsAfterGrace()
    {
        var tracker = new BatteryTracker();
        tracker.Update(BatteryParser.Parse(AwakePoll), T0);

        Assert.Single(tracker.Update([], T0.AddMinutes(10)));
        Assert.Empty(tracker.Update([], T0.AddMinutes(31)));
    }

    [Fact]
    public void Rename_ReplacesDriverName()
    {
        var tracker = new BatteryTracker();

        IReadOnlyList<DeviceBattery> list = tracker.Update(BatteryParser.Parse(AwakePoll), T0, new Dictionary<string, string> { ["incott:522C"] = "G23 Pro" });

        Assert.Equal("G23 Pro", list[0].Name);
    }
}

public class StateRulesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 23, 22, 0, 0, TimeSpan.FromHours(7));

    private static NowPlaying Session(string app, bool playing, int secondsAgo) => new()
    {
        AppId = app,
        Title = app + " song",
        IsPlaying = playing,
        PositionAt = T0.AddSeconds(-secondsAgo),
        Duration = TimeSpan.FromMinutes(4),
    };

    [Fact]
    public void PickMedia_PrefersPlayingOverPausedCurrent()
    {
        NowPlaying? pick = StateRules.PickMedia([Session("Spotify", false, 1), Session("Chrome", true, 30)], currentAppId: "Spotify");

        Assert.Equal("Chrome", pick?.AppId);
    }

    [Fact]
    public void PickMedia_PausedCurrentWinsWhenNothingPlays()
    {
        NowPlaying? pick = StateRules.PickMedia([Session("Spotify", false, 1), Session("Chrome", false, 30)], currentAppId: "Chrome");

        Assert.Equal("Chrome", pick?.AppId);
    }

    [Fact]
    public void PositionNow_AdvancesWhilePlaying_ClampsToDuration()
    {
        // Chrome reported 3.16 s once and then stayed silent.
        NowPlaying np = Session("Chrome", true, 0) with { Position = TimeSpan.FromSeconds(3.16) };

        Assert.Equal(TimeSpan.FromSeconds(13.16), np.PositionNow(T0.AddSeconds(10)));
        Assert.Equal(TimeSpan.FromMinutes(4), np.PositionNow(T0.AddHours(1)));
        Assert.Equal(TimeSpan.FromSeconds(3.16), (np with { IsPlaying = false }).PositionNow(T0.AddSeconds(10)));
    }

    [Fact]
    public void MergeDevices_DsxControllersReplaceBatteryHubGamepads()
    {
        var hubPad = new DeviceBattery { Key = "ps:0CE6", Name = "DualSense", Kind = PeripheralKind.Gamepad, Percent = 50 };
        var mouse = new DeviceBattery { Key = "incott:522C", Name = "Incott mouse", Kind = PeripheralKind.Mouse, Percent = 76 };
        List<DeviceBattery> dsx = [.. StateRules.FromDsx(
            [new DsxDevice("aa:bb:cc:dd:ee:ff", "Player One", "Discharging", "40", "BLUETOOTH", "DUALSENSE", "Pad One")], T0)];

        ValueList<DeviceBattery> merged = StateRules.MergeDevices([hubPad, mouse], dsx);

        Assert.Equal(["Incott mouse", "Pad One"], merged.Select(d => d.Name));
        Assert.Equal(40, merged[1].Percent);
        Assert.Equal("Bluetooth", merged[1].Via);
        Assert.False(merged[1].Charging);
    }

    [Fact]
    public void MergeDevices_DsxRunning_DropsItsVirtualWiredPad()
    {
        // DSX shows games a virtual DualSense that looks wired; BatteryHub reads it at 100 % and charging.
        var virtualPad = new DeviceBattery { Key = "ps:0CE6:1", Name = "DualSense", Kind = PeripheralKind.Gamepad, Percent = 100, Charging = true, Via = "USB cable" };
        var otherPad = new DeviceBattery { Key = "gamesir:1", Name = "GameSir", Kind = PeripheralKind.Gamepad, Percent = 70 };
        List<DeviceBattery> dsx = [.. StateRules.FromDsx(
            [new DsxDevice("aa:bb:cc:dd:ee:ff", "Player One", "discharging", "40", "bluetooth", "dualSense", "Pad One")], T0)];

        Assert.Equal(["GameSir", "Pad One"], StateRules.MergeDevices([virtualPad, otherPad], dsx, dsxRunning: true).Select(d => d.Name));
        // DSX running with no pad yet (first level pending, or a query in between): the virtual pad still must not show.
        Assert.Equal(["GameSir"], StateRules.MergeDevices([virtualPad, otherPad], [], dsxRunning: true).Select(d => d.Name));
        // No DSX: BatteryHub's pad is the real one.
        Assert.Equal(["DualSense", "GameSir"], StateRules.MergeDevices([virtualPad, otherPad], [], dsxRunning: false).Select(d => d.Name));
    }

    [Fact]
    public void AppState_EqualContent_IsEqual()
    {
        var a = new AppState { Devices = new ValueList<DeviceBattery>([new DeviceBattery { Key = "k", Name = "n", Percent = 1 }]) };
        var b = new AppState { Devices = new ValueList<DeviceBattery>([new DeviceBattery { Key = "k", Name = "n", Percent = 1 }]) };

        Assert.Equal(a, b);
        Assert.NotEqual(a, b with { Media = Session("Chrome", true, 0) });
    }
}
