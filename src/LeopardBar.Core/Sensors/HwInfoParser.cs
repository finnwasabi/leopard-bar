using System.Buffers.Binary;
using System.Text;

namespace LeopardBar.Core.Sensors;

/// <summary>
/// Reads the block HWiNFO publishes as <c>Global\HWiNFO_SENS_SM2</c> while "Shared Memory Support" is on. The header says
/// where the sensor and reading tables start and how long their elements are, so newer versions that append fields still
/// parse. Every offset is checked: the block belongs to another program.
/// </summary>
public static class HwInfoParser
{
    private const uint Signature = 0x53695748; // "HWiS"
    private const int NameLength = 128;

    public static List<NamedReading> Parse(ReadOnlySpan<byte> block)
    {
        var list = new List<NamedReading>();
        if (block.Length < 44 || U32(block, 0) != Signature)
        {
            return list;
        }

        long sensors = U32(block, 20), sensorSize = U32(block, 24), sensorCount = U32(block, 28);
        long readings = U32(block, 32), readingSize = U32(block, 36), readingCount = U32(block, 40);
        if (sensorSize < 8 + (2 * NameLength) || readingSize < 292 || sensorCount > 1024 || readingCount > 16384
            || sensors + (sensorSize * sensorCount) > block.Length || readings + (readingSize * readingCount) > block.Length)
        {
            return list;
        }

        var names = new string[sensorCount];
        for (int i = 0; i < names.Length; i++)
        {
            names[i] = Text(block.Slice((int)(sensors + (i * sensorSize)) + 8, NameLength));
        }

        for (int i = 0; i < readingCount; i++)
        {
            ReadOnlySpan<byte> r = block.Slice((int)(readings + (i * readingSize)), (int)readingSize);
            ReadingKind kind = U32(r, 0) switch
            {
                1 => ReadingKind.Temperature,
                2 => ReadingKind.Voltage,
                3 => ReadingKind.Fan,
                5 => ReadingKind.Power,
                6 => ReadingKind.Clock,
                7 => ReadingKind.Load,
                _ => ReadingKind.Other,
            };
            uint sensor = U32(r, 4);
            double value = BinaryPrimitives.ReadDoubleLittleEndian(r[284..]);
            if (kind != ReadingKind.Other && sensor < names.Length && double.IsFinite(value))
            {
                // The original label: the user may have renamed the other one.
                bool fahrenheit = kind == ReadingKind.Temperature && Text(r.Slice(268, 16)).EndsWith('F');
                list.Add(new NamedReading(names[sensor], Text(r.Slice(12, NameLength)), kind, fahrenheit ? (value - 32) / 1.8 : value));
            }
        }

        return list;
    }

    private static uint U32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);

    private static string Text(ReadOnlySpan<byte> field)
    {
        int end = field.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end < 0 ? field : field[..end]);
    }
}
