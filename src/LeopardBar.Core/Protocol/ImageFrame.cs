using LeopardBar.Core.Panel;

namespace LeopardBar.Core.Protocol;

public static class ImageFrame
{
    /// <summary>The panel's CLEAR sequence.</summary>
    public static ReadOnlySpan<byte> Clear => [0xFF, 0xD9, 0xFF, 0xD9, 0x00, 0x00, 0x00, 0x00];

    /// <summary>Firmware newer than 2.8: <c>len u32 LE | jpeg | sum16 LE</c>, sum over the length bytes and the JPEG.</summary>
    public static byte[] Wrap(ReadOnlySpan<byte> jpeg)
    {
        var frame = new byte[jpeg.Length + 6];
        uint n = (uint)jpeg.Length;
        frame[0] = (byte)n;
        frame[1] = (byte)(n >> 8);
        frame[2] = (byte)(n >> 16);
        frame[3] = (byte)(n >> 24);
        jpeg.CopyTo(frame.AsSpan(4));
        ushort sum = Checksum.Sum16(frame.AsSpan(0, jpeg.Length + 4));
        frame[^2] = (byte)sum;
        frame[^1] = (byte)(sum >> 8);
        return frame;
    }

    /// <summary>Same layout as <see cref="Wrap"/>, written into a pooled buffer.</summary>
    public static FrameBuffer WrapInto(ReadOnlySpan<byte> jpeg, FramePool pool)
    {
        ArgumentNullException.ThrowIfNull(pool);
        FrameBuffer frame = pool.Rent(jpeg.Length + 6);
        Span<byte> span = frame.Writable;
        uint n = (uint)jpeg.Length;
        span[0] = (byte)n;
        span[1] = (byte)(n >> 8);
        span[2] = (byte)(n >> 16);
        span[3] = (byte)(n >> 24);
        jpeg.CopyTo(span[4..]);
        ushort sum = Checksum.Sum16(span[..(jpeg.Length + 4)]);
        span[^2] = (byte)sum;
        span[^1] = (byte)(sum >> 8);
        return frame;
    }
}
