namespace LeopardBar.Render.Tests;

public class PanelCanvasTests
{
    [Fact]
    public void DesignSize_IsLandscape()
    {
        Assert.True(PanelCanvas.DesignWidth > PanelCanvas.DesignHeight);
    }
}
