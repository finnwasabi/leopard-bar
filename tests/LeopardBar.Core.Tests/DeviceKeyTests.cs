using LeopardBar.Core.State;
using LeopardBar.Core.Themes;

namespace LeopardBar.Core.Tests;

public sealed class DeviceKeyTests
{
    private static DeviceBattery Pad(string key, int? percent, bool charging = false) =>
        new() { Key = key, Name = key, Kind = PeripheralKind.Gamepad, Percent = percent, Charging = charging };

    private static AppState With(params DeviceBattery[] devices) => new() { Devices = new ValueList<DeviceBattery>(devices) };

    [Fact]
    public void PluralKey_ListsUpToTwo()
    {
        AppState state = With(Pad("a", 60), Pad("b", 40, charging: true), Pad("c", 90));
        Assert.Equal("60% 40%" + DataKeys.ChargingMark, DataKeys.Resolve("device.gamepads.battery", state, default).Text);
        Assert.Equal(2, DataKeys.DevicesFor("device.gamepads.battery", state).Count);
    }

    [Fact]
    public void PluralKey_OneOrNone()
    {
        Assert.Equal("60%", DataKeys.Resolve("device.gamepads.battery", With(Pad("a", 60)), default).Text);
        Assert.Equal("--%", DataKeys.Resolve("device.gamepads.battery", With(Pad("a", null)), default).Text);
        Assert.Equal(DataValue.None, DataKeys.Resolve("device.gamepads.battery", With(), default));
    }

    [Fact]
    public void SingularKeys_StillPickTheFirst()
    {
        AppState state = With(Pad("a", 60), Pad("b", 40));
        Assert.Equal(60, DataKeys.Resolve("device.gamepad.battery", state, default).Number);
        Assert.Single(DataKeys.DevicesFor("device.gamepad.battery", state));
        Assert.Single(DataKeys.DevicesFor("device.b.battery", state));
        Assert.Empty(DataKeys.DevicesFor("cpu.usage", state));
    }
}
