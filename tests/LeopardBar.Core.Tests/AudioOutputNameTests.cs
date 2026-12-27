using LeopardBar.Core.State;
using LeopardBar.Core.Themes;

namespace LeopardBar.Core.Tests;

public class AudioOutputNameTests
{
    [Theory]
    [InlineData("Speakers (Headset 3)", "Headset 3")]
    [InlineData("Headphones (2- Arctis Nova 7)", "Arctis Nova 7")]
    [InlineData("Speakers (Realtek(R) Audio)", "Realtek(R) Audio")]
    [InlineData("SteelSeries Sonar - Gaming", "SteelSeries Sonar - Gaming")]
    [InlineData("  Speakers (Headset 3)  ", "Headset 3")]
    [InlineData("Speakers ()", "Speakers ()")]
    [InlineData("(Odd)", "(Odd)")]
    public void DeviceNameDropsTheEndpointKind(string endpoint, string expected) => Assert.Equal(expected, DataKeys.DeviceName(endpoint));

    [Fact]
    public void DeviceKeyResolvesFromTheOutput()
    {
        var state = new AppState { Output = new AudioOutput("Speakers (Headset 3)", "sonar") };
        Assert.Equal("Headset 3", DataKeys.Resolve("audio.output.device", state, default).Text);
        Assert.Equal("Speakers (Headset 3)", DataKeys.Resolve("audio.output.name", state, default).Text);
        Assert.Null(DataKeys.Resolve("audio.output.device", new AppState(), default).Text);
    }
}
