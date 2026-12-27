using LeopardBar.Core.Devices;
using LeopardBar.Core.State;

namespace LeopardBar.Core.Tests;

public class DsxConsoleJsonTests
{
    // Shape of "DSX_Console list devices --json" from DSX 3.2.0.11, measured 28/11/2026 (camelCase, enums as camelCase
    // strings). Fake values.
    private const string TwoPads = """
        {
          "success": true,
          "controllers": [
            { "key": "k1", "id": "AA:BB:CC:00:00:01", "name": "DualSense Wireless Controller", "model": "DualSense",
              "family": "dualSense", "connection": "bluetooth", "activeProfile": "Pad one", "batteryPercent": 40, "power": "discharging",
              "index": 1, "alias": "Pad 1", "virtualDevice": "dualsense" },
            { "key": "k2", "id": "AA:BB:CC:00:00:02", "name": "DualSense Wireless Controller", "model": "DualSense",
              "family": "dualSense", "connection": "usb", "activeProfile": "Pad two", "batteryPercent": 100, "power": "charging",
              "index": 2, "virtualDevice": "xbox360" }
          ]
        }
        """;

    [Fact]
    public void ParseConsoleJson_TwoPads_MapsLikeThePipe()
    {
        List<DsxDevice> pads = DsxParser.ParseConsoleJson(TwoPads)!;

        Assert.Equal(2, pads.Count);
        Assert.Equal("AA:BB:CC:00:00:01", pads[0].Mac);
        Assert.Equal("Pad 1", pads[0].Name);
        Assert.Equal(40, pads[0].BatteryPercent);
        Assert.Equal("Pad one", pads[0].ActiveProfile);
        Assert.Equal("DualSense Wireless Controller", pads[1].Name);

        List<DeviceBattery> devices = [.. StateRules.FromDsx(pads, DateTimeOffset.UnixEpoch)];
        Assert.Equal("dsx:AA:BB:CC:00:00:01", devices[0].Key);
        Assert.False(devices[0].Charging);
        Assert.True(devices[1].Charging);
        Assert.Equal("Bluetooth", devices[0].Via);
        Assert.Equal("USB cable", devices[1].Via);
    }

    [Fact]
    public void ParseConsoleJson_NoControllers_Empty() =>
        Assert.Empty(DsxParser.ParseConsoleJson("""{ "success": true, "controllers": [] }""")!);

    [Fact]
    public void ParseConsoleJson_Failure_Null() =>
        Assert.Null(DsxParser.ParseConsoleJson("""{ "success": false, "error": "offline" }"""));

    [Fact]
    public void ParseConsoleJson_NoBattery_PercentNull() =>
        Assert.Null(DsxParser.ParseConsoleJson("""{ "success": true, "controllers": [ { "id": "X", "power": "unknown" } ] }""")![0].BatteryPercent);

    [Fact]
    public void ParseConsoleJson_OlderFieldNames_StillRead()
    {
        DsxDevice pad = DsxParser.ParseConsoleJson("""{ "success": true, "controllers": [ { "id": "X", "profile": "P", "battery": 55 } ] }""")![0];

        Assert.Equal(55, pad.BatteryPercent);
        Assert.Equal("P", pad.ActiveProfile);
    }
}
