namespace LeopardBar.Sources.Tests;

public class PanelUsbIdsTests
{
    [Fact]
    public void JungleLeopardId_IsPreferred()
    {
        Assert.Equal(0x33C3, PanelUsbIds.VendorId);
        Assert.Equal(0x7792, PanelUsbIds.ProductIds[0]);
    }
}
