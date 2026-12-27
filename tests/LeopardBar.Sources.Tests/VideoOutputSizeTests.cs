using LeopardBar.Sources.Video;

namespace LeopardBar.Sources.Tests;

public class VideoOutputSizeTests
{
    [Theory]
    [InlineData(1920, 823, 2520, 1080, 1920, 824)] // odd heights round up to even
    [InlineData(1920, 462, 4488, 1080, 1920, 462)]
    [InlineData(200, 113, 1920, 1080, 200, 114)]
    [InlineData(3000, 2000, 2520, 1080, 2520, 1080)] // never larger than the file
    [InlineData(1919, 1079, 1920, 1080, 1920, 1080)] // within a pixel: native, no scaling pass
    [InlineData(0, 0, 1920, 1080, 1920, 1080)] // no request
    [InlineData(1, 1, 1920, 1080, 2, 2)]
    public void OutputSize_RoundsToEvenAndOnlyShrinks(int w, int h, int nw, int nh, int ew, int eh) =>
        Assert.Equal((ew, eh), VideoPlayer.OutputSize(w, h, nw, nh));
}
