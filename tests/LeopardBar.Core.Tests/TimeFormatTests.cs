using LeopardBar.Core.Themes;

namespace LeopardBar.Core.Tests;

public class TimeFormatTests
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 28, 13, 5, 9, TimeSpan.FromHours(7));

    [Theory]
    [InlineData("H", "13")]
    [InlineData("m", "5")]
    [InlineData("HH:mm", "13:05")]
    [InlineData(null, "2026/11/28 13:05:09")]
    [InlineData("", "2026/11/28 13:05:09")]
    public void FormatTime_HalfTypedFormats_DoNotThrow(string? format, string expected) =>
        Assert.Equal(expected, DataKeys.FormatTime(Noon, format, "yyyy/MM/dd HH:mm:ss"));

    [Fact]
    public void FormatTime_InvalidFormat_FallsBack() =>
        Assert.Equal("2026/11/28 13:05:09", DataKeys.FormatTime(Noon, "%", "yyyy/MM/dd HH:mm:ss"));
}
