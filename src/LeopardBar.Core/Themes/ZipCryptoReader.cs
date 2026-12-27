using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace LeopardBar.Core.Themes;

/// <summary>One file inside a ZIP archive.</summary>
public sealed record ZipEntryData(string Name, byte[] Data);

/// <summary>
/// Minimal ZIP reader that also handles traditional PKWARE encryption (ZipCrypto), which
/// <see cref="System.IO.Compression"/> cannot read. Vendor <c>.ht</c> theme packages use it with the password <c>ht</c>.
/// Supports stored and deflated entries, checks every CRC, and refuses ZIP64 and AES (not used by the vendor).
/// </summary>
public static class ZipCryptoReader
{
    private const uint EndOfCentralDirectory = 0x06054b50;
    private const uint CentralHeader = 0x02014b50;
    private const uint LocalHeader = 0x04034b50;

    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>Reads every file entry (directories are skipped).</summary>
    /// <exception cref="InvalidDataException">The archive is damaged, uses an unsupported feature, or the password is wrong.</exception>
    public static List<ZipEntryData> ReadAll(ReadOnlySpan<byte> zip, string? password = null)
    {
        int eocd = FindEndOfCentralDirectory(zip);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(zip[(eocd + 10)..]);
        uint cdOffset = BinaryPrimitives.ReadUInt32LittleEndian(zip[(eocd + 16)..]);
        if (cdOffset == uint.MaxValue || count == ushort.MaxValue)
        {
            throw new InvalidDataException("ZIP64 archives are not supported.");
        }

        var entries = new List<ZipEntryData>(count);
        int p = checked((int)cdOffset);
        for (int i = 0; i < count; i++)
        {
            Require(zip, p, 46);
            if (BinaryPrimitives.ReadUInt32LittleEndian(zip[p..]) != CentralHeader)
            {
                throw new InvalidDataException("Bad central directory entry.");
            }

            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(zip[(p + 8)..]);
            ushort method = BinaryPrimitives.ReadUInt16LittleEndian(zip[(p + 10)..]);
            ushort time = BinaryPrimitives.ReadUInt16LittleEndian(zip[(p + 12)..]);
            uint crc = BinaryPrimitives.ReadUInt32LittleEndian(zip[(p + 16)..]);
            uint compressed = BinaryPrimitives.ReadUInt32LittleEndian(zip[(p + 20)..]);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(zip[(p + 24)..]);
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(zip[(p + 28)..]);
            int extraLength = BinaryPrimitives.ReadUInt16LittleEndian(zip[(p + 30)..]);
            int commentLength = BinaryPrimitives.ReadUInt16LittleEndian(zip[(p + 32)..]);
            uint localOffset = BinaryPrimitives.ReadUInt32LittleEndian(zip[(p + 42)..]);
            Require(zip, p + 46, nameLength);
            string name = DecodeName(zip.Slice(p + 46, nameLength), (flags & 0x800) != 0);
            p += 46 + nameLength + extraLength + commentLength;

            if (name.EndsWith('/') || name.EndsWith('\\'))
            {
                continue;
            }

            int local = checked((int)localOffset);
            Require(zip, local, 30);
            if (BinaryPrimitives.ReadUInt32LittleEndian(zip[local..]) != LocalHeader)
            {
                throw new InvalidDataException($"Bad local header for {name}.");
            }

            int dataStart = local + 30 + BinaryPrimitives.ReadUInt16LittleEndian(zip[(local + 26)..])
                + BinaryPrimitives.ReadUInt16LittleEndian(zip[(local + 28)..]);
            Require(zip, dataStart, (int)compressed);
            ReadOnlySpan<byte> raw = zip.Slice(dataStart, (int)compressed);

            byte[]? decrypted = null;
            if ((flags & 1) != 0)
            {
                if (password is null)
                {
                    throw new InvalidDataException($"{name} is encrypted and no password was given.");
                }

                if ((flags & 0x40) != 0)
                {
                    throw new InvalidDataException("Strong (AES) encryption is not supported.");
                }

                decrypted = Decrypt(raw, password, (flags & 8) != 0 ? (byte)(time >> 8) : (byte)(crc >> 24));
                raw = decrypted;
            }

            byte[] data = method switch
            {
                0 => raw.ToArray(),
                8 => Inflate(raw, size),
                _ => throw new InvalidDataException($"{name} uses compression method {method}, which is not supported."),
            };

            if (data.Length != size || Crc32(data) != crc)
            {
                throw new InvalidDataException($"{name} failed its CRC check (wrong password or damaged file).");
            }

            entries.Add(new ZipEntryData(name, data));
        }

        return entries;
    }

    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static byte[] Decrypt(ReadOnlySpan<byte> raw, string password, byte check)
    {
        if (raw.Length < 12)
        {
            throw new InvalidDataException("Encrypted entry is too short.");
        }

        uint k0 = 0x12345678, k1 = 0x23456789, k2 = 0x34567890;
        void Update(byte b)
        {
            k0 = CrcTable[(k0 ^ b) & 0xFF] ^ (k0 >> 8);
            k1 = ((k1 + (k0 & 0xFF)) * 134775813) + 1;
            k2 = CrcTable[(k2 ^ (k1 >> 24)) & 0xFF] ^ (k2 >> 8);
        }

        byte Next(byte c)
        {
            uint temp = (k2 | 2) & 0xFFFF;
            byte plain = (byte)(c ^ (byte)((temp * (temp ^ 1)) >> 8));
            Update(plain);
            return plain;
        }

        foreach (byte b in Encoding.UTF8.GetBytes(password))
        {
            Update(b);
        }

        byte last = 0;
        for (int i = 0; i < 12; i++)
        {
            last = Next(raw[i]);
        }

        if (last != check)
        {
            throw new InvalidDataException("Wrong password.");
        }

        var output = new byte[raw.Length - 12];
        for (int i = 12; i < raw.Length; i++)
        {
            output[i - 12] = Next(raw[i]);
        }

        return output;
    }

    private static byte[] Inflate(ReadOnlySpan<byte> raw, uint size)
    {
        // The size comes from the archive header; a broken or hostile header must not make us allocate gigabytes.
        // The largest vendor theme video measured is far below this (944 MB for all 202 packages together).
        const uint MaxEntryBytes = 512 * 1024 * 1024;
        if (size > MaxEntryBytes)
        {
            throw new InvalidDataException($"An entry claims {size} bytes, more than a theme can hold.");
        }

        var output = new byte[size];
        using var input = new MemoryStream(raw.ToArray(), writable: false);
        using var inflater = new DeflateStream(input, CompressionMode.Decompress);
        int read = 0;
        while (read < output.Length)
        {
            int n = inflater.Read(output, read, output.Length - read);
            if (n == 0)
            {
                break;
            }

            read += n;
        }

        return read == output.Length ? output : output[..read];
    }

    private static string DecodeName(ReadOnlySpan<byte> bytes, bool utf8Flag)
    {
        if (utf8Flag)
        {
            return Encoding.UTF8.GetString(bytes);
        }

        // Without the UTF-8 flag the name is in the archiver's code page. Vendor packages are made on Chinese Windows,
        // so try strict UTF-8 first and fall back to GBK (code page 936).
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(936).GetString(bytes);
        }
    }

    private static int FindEndOfCentralDirectory(ReadOnlySpan<byte> zip)
    {
        int stop = Math.Max(0, zip.Length - 22 - 65535);
        for (int i = zip.Length - 22; i >= stop; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(zip[i..]) == EndOfCentralDirectory)
            {
                return i;
            }
        }

        throw new InvalidDataException("Not a ZIP archive.");
    }

    private static void Require(ReadOnlySpan<byte> zip, int offset, int length)
    {
        if (offset < 0 || length < 0 || offset + length > zip.Length)
        {
            throw new InvalidDataException("ZIP archive is truncated.");
        }
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}
