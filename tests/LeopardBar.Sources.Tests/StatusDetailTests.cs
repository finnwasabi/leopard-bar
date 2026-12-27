namespace LeopardBar.Sources.Tests;

public class StatusDetailTests
{
    [Theory]
    [InlineData("1 device(s), poll 41 ms", "1 device(s), poll 3512 ms")]
    [InlineData("3 ms per scan", "27 ms per scan")]
    [InlineData("2 controller(s)", "1 controller(s)")]
    [InlineData("AIDA64", "AIDA64")]
    public void SameShape_OnlyNumbersDiffer_True(string a, string b) => Assert.True(StatusDetail.SameShape(a, b));

    [Theory]
    [InlineData("Windows only (open AIDA64 with shared memory on for temperatures)", "AIDA64")]
    [InlineData("DSX is not running", "2 controller(s)")]
    [InlineData("1 device(s), poll 41 ms", "1 device(s), poll 41 ms, 1 waiting for a first level")]
    [InlineData("Sonar", "Windows default (Sonar is not running)")]
    public void SameShape_DifferentMeaning_False(string a, string b) => Assert.False(StatusDetail.SameShape(a, b));
}
