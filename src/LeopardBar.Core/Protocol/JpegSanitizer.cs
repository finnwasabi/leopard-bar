namespace LeopardBar.Core.Protocol;

/// <summary>
/// The panel firmware can freeze on JPEGs that carry metadata segments (APP1 EXIF, APP2 ICC, APP13 ...).
/// This keeps a baseline JPEG to the segments a decoder needs: SOI, APP0 (JFIF), DQT, SOF0, DHT, DRI, SOS with the scan, EOI.
/// </summary>
public static class JpegSanitizer
{
    public static byte[] Strip(ReadOnlySpan<byte> jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            throw new FormatException("Not a JPEG (missing SOI).");
        }

        var output = new List<byte>(jpeg.Length) { 0xFF, 0xD8 };
        int pos = 2;
        while (pos + 4 <= jpeg.Length)
        {
            if (jpeg[pos] != 0xFF)
            {
                throw new FormatException($"Expected a marker at offset {pos}.");
            }

            byte marker = jpeg[pos + 1];
            int segEnd = pos + 2 + ((jpeg[pos + 2] << 8) | jpeg[pos + 3]);
            if (segEnd > jpeg.Length)
            {
                throw new FormatException("Truncated JPEG segment.");
            }

            if (marker == 0xDA)
            {
                // Start of scan: keep it and the entropy-coded data through EOI.
                output.AddRange(jpeg[pos..].ToArray());
                return [.. output];
            }

            if (marker == 0xC2)
            {
                throw new FormatException("Progressive JPEG is not supported by the panel.");
            }

            if (marker is 0xE0 or 0xDB or 0xC0 or 0xC4 or 0xDD)
            {
                output.AddRange(jpeg[pos..segEnd].ToArray());
            }

            pos = segEnd;
        }

        throw new FormatException("JPEG has no scan.");
    }

    /// <summary>True when the JPEG is baseline and carries only the segments <see cref="Strip"/> keeps. No allocation.</summary>
    public static bool IsClean(ReadOnlySpan<byte> jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            return false;
        }

        int pos = 2;
        while (pos + 4 <= jpeg.Length && jpeg[pos] == 0xFF)
        {
            byte marker = jpeg[pos + 1];
            if (marker == 0xDA)
            {
                return true;
            }

            if (marker is not (0xE0 or 0xDB or 0xC0 or 0xC4 or 0xDD))
            {
                return false;
            }

            pos += 2 + ((jpeg[pos + 2] << 8) | jpeg[pos + 3]);
        }

        return false;
    }

    /// <summary>Lists the marker bytes before the scan, for logs and tests.</summary>
    public static List<byte> Markers(ReadOnlySpan<byte> jpeg)
    {
        var markers = new List<byte>();
        int pos = 2;
        while (pos + 4 <= jpeg.Length && jpeg[pos] == 0xFF)
        {
            byte marker = jpeg[pos + 1];
            markers.Add(marker);
            if (marker == 0xDA)
            {
                break;
            }

            pos += 2 + ((jpeg[pos + 2] << 8) | jpeg[pos + 3]);
        }

        return markers;
    }
}
