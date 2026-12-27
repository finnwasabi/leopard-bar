namespace LeopardBar.Core.Protocol;

public static class Checksum
{
    /// <summary>Sum of all bytes, masked to 16 bits.</summary>
    public static ushort Sum16(ReadOnlySpan<byte> bytes)
    {
        uint sum = 0;
        foreach (byte b in bytes)
        {
            sum += b;
        }

        return (ushort)(sum & 0xFFFF);
    }
}
