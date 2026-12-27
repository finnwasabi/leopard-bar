using LeopardBar.Sources.Sensors;
using LeopardBar.Sources.Side;

namespace LeopardBar.Sources.Tests;

public class WindowsStatsTests
{
    [Fact]
    public void ReadsTheMemorySpeedPastOtherStructures()
    {
        var memory = new byte[0x28];
        memory[0] = 17;
        memory[1] = 0x28;
        memory[0x20] = 0x80; // 3200
        memory[0x21] = 0x0C;
        byte[] table = [.. new byte[8], 1, 4, 0, 0, (byte)'a', 0, (byte)'b', 0, 0, .. memory, 0, 0, 127, 4, 0, 0, 0, 0];
        Assert.Equal(3200, WindowsStats.MemoryMhzFrom(table));
        for (int length = 0; length < 50; length++)
        {
            Assert.Null(WindowsStats.MemoryMhzFrom(table.AsSpan(0, length)));
        }
    }

    [Fact]
    public void FillsInTheCommandPlaceholders() =>
        Assert.Equal(["known=a-1,b.2", "weather=1", "x"], SideFeed.Arguments(["known={known}", "weather={weather}", "x"], ["a-1", "b.2", "c;rm"], weather: true));

    [Theory]
    [InlineData("AMD Ryzen 7 5700X3D 8-Core Processor           ", "AMD Ryzen 7 5700X3D")]
    [InlineData("AMD Ryzen 7 7840U w/ Radeon  780M Graphics", "AMD Ryzen 7 7840U")]
    [InlineData("AMD Ryzen 5 5600G with Radeon Graphics", "AMD Ryzen 5 5600G")]
    [InlineData("12th Gen Intel(R) Core(TM) i7-12700K", "12th Gen Intel Core i7-12700K")]
    [InlineData("Intel(R) Core(TM) i5-8400 CPU @ 2.80GHz", "Intel Core i5-8400")]
    public void ShortensCpuNames(string full, string expected) => Assert.Equal(expected, SystemSensors.ShortCpuName(full));

    [Theory]
    [InlineData(305, 32.0)]
    [InlineData(0, null)]
    [InlineData(65535, null)]
    public void ReadsTheDriveTemperatureFromTheHealthPage(int kelvin, double? expected) =>
        Assert.Equal(expected, WindowsStats.NvmeTempFrom([0, (byte)kelvin, (byte)(kelvin >> 8), 100]));
}
