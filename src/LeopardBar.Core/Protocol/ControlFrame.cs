namespace LeopardBar.Core.Protocol;

/// <summary>
/// Control frame layout: <c>55 AA | len u16 LE | op | payload | sum16 LE</c>,
/// where <c>len = payload + 7</c> and <c>sum16</c> is the sum of all preceding bytes, masked to 16 bits.
/// </summary>
public static class ControlFrame
{
    public const byte Magic0 = 0x55;
    public const byte Magic1 = 0xAA;
    public const int Overhead = 7;

    public static byte[] Build(PanelOp op, ReadOnlySpan<byte> payload = default)
    {
        int length = payload.Length + Overhead;
        if (length > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(payload), "Control frame payload is too large.");
        }

        var frame = new byte[length];
        frame[0] = Magic0;
        frame[1] = Magic1;
        frame[2] = (byte)(length & 0xFF);
        frame[3] = (byte)(length >> 8);
        frame[4] = (byte)op;
        payload.CopyTo(frame.AsSpan(5));

        ushort sum = Checksum.Sum16(frame.AsSpan(0, length - 2));
        frame[length - 2] = (byte)(sum & 0xFF);
        frame[length - 1] = (byte)(sum >> 8);
        return frame;
    }
}
