using LeopardBar.Sources.Sensors;

namespace LeopardBar.Sources.Tests;

public sealed class GpuVendorStatsTests
{
    private static int[] Log(params (int Id, int Value)[] values)
    {
        int[] log = new int[512];
        foreach ((int id, int value) in values)
        {
            (log[id * 2], log[(id * 2) + 1]) = (1, value);
        }

        return log;
    }

    [Fact]
    public void ReadsWhatTheCardSupports()
    {
        GpuVendorReading r = GpuVendorStats.FromAdl(Log((1, 76), (8, 35), (14, 0), (21, 719), (23, 30), (27, 42), (73, 39)));

        Assert.Equal(39, r.PowerW); // the board, not only the chip
        Assert.Equal(42, r.HotspotC);
        Assert.Equal(0.719, r.Voltage);
        Assert.Equal(0, r.FanRpm); // stopped is a reading
        Assert.Equal(35, r.TempC);
        Assert.Equal(76, r.ClockMhz);
        Assert.Null(r.CpuTempC);
    }

    [Fact]
    public void FallsBackToTheChipAndDropsNonsense()
    {
        GpuVendorReading r = GpuVendorStats.FromAdl(Log((23, 30), (27, 0), (8, 65535), (32, 51)));

        Assert.Equal(30, r.PowerW);
        Assert.Null(r.HotspotC);
        Assert.Null(r.TempC);
        Assert.Equal(51, r.CpuTempC);
    }

    [Fact]
    public void AMissingSensorIsNotZero() => Assert.Equal(default, GpuVendorStats.FromAdl(new int[512]));

    [Fact]
    public void ACardThatIsNotThereGivesNothing()
    {
        using var stats = new GpuVendorStats();
        Assert.Equal(default, stats.Read(254));
    }
}
