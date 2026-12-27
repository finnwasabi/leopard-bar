using LeopardBar.Core.Protocol;

namespace LeopardBar.Core.Tests;

public class ControlFrameTests
{
    [Fact]
    public void GetInfo_WithoutPayload_HasMagicLengthOpAndChecksum()
    {
        byte[] frame = ControlFrame.Build(PanelOp.GetInfo);

        // 55 AA 07 00 06, sum = 0x55 + 0xAA + 0x07 + 0x00 + 0x06 = 0x10C
        Assert.Equal(new byte[] { 0x55, 0xAA, 0x07, 0x00, 0x06, 0x0C, 0x01 }, frame);
    }

    [Fact]
    public void Brightness_WithPayload_CountsPayloadInLengthAndChecksum()
    {
        byte[] frame = ControlFrame.Build(PanelOp.Brightness, [80]);

        Assert.Equal(8, frame.Length);
        Assert.Equal(8, frame[2] | (frame[3] << 8));
        Assert.Equal(80, frame[5]);
        Assert.Equal(Checksum.Sum16(frame.AsSpan(0, 6)), (ushort)(frame[6] | (frame[7] << 8)));
    }

    [Fact]
    public void PanelOp_OnlyContainsReadAndDisplayOpcodes()
    {
        byte[] allowed = [0x03, 0x06, 0x11];

        Assert.Equal(allowed, Enum.GetValues<PanelOp>().Select(op => (byte)op).Order().ToArray());
    }
}
