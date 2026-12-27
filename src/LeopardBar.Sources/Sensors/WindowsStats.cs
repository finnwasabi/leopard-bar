using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace LeopardBar.Sources.Sensors;

/// <summary>
/// Clock, disk, network and memory speed from Windows itself: performance counters, the storage stack, the interface
/// table and SMBIOS. No driver and no administrator rights. Every value is optional; a counter Windows does not have
/// is left out.
/// </summary>
public sealed unsafe partial class WindowsStats : IDisposable
{
    private const uint PdhDouble = 0x200;
    private nint _query;
    private nint _performance, _idle, _read, _write, _power;
    private readonly double? _baseMhz = ReadBaseMhz();
    private ulong _lastIn, _lastOut;
    private long _lastNet;
    private SafeFileHandle? _disk;
    private bool _diskTried;
    private double? _diskTemp;
    private long _diskTempAt;

    public WindowsStats()
    {
        if (PdhOpenQueryW(null, 0, out _query) != 0)
        {
            _query = 0;
            return;
        }

        _performance = Add(@"\Processor Information(_Total)\% Processor Performance");
        _idle = Add(@"\PhysicalDisk(_Total)\% Idle Time");
        _read = Add(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
        _write = Add(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");

        // The energy meter Windows 11 has for the processor (RAPL). Windows 10 and some processors do not have it.
        _power = Add(@"\Energy Meter(RAPL_Package0_PKG)\Power");
        _ = PdhCollectQueryData(_query);
    }

    /// <summary>Effective memory speed in MT/s, null when the firmware does not say.</summary>
    public double? MemoryMhz { get; } = ReadMemoryMhz();

    public double? CpuClockMhz { get; private set; }

    /// <summary>Package power in watts.</summary>
    public double? CpuPowerW { get; private set; }

    public double? DiskPercent { get; private set; }

    public double? DiskReadMBps { get; private set; }

    public double? DiskWriteMBps { get; private set; }

    public double? DiskUsedGb { get; private set; }

    public double? DiskTotalGb { get; private set; }

    public double? DiskTempC => _diskTemp;

    public double? NetDownKBps { get; private set; }

    public double? NetUpKBps { get; private set; }

    /// <summary>Reads everything once. Rates cover the time since the last call.</summary>
    public void Refresh()
    {
        if (_query != 0 && PdhCollectQueryData(_query) == 0)
        {
            CpuClockMhz = Value(_performance) is { } p && _baseMhz is { } mhz && p > 0 ? p / 100 * mhz : null;
            CpuPowerW = Value(_power) / 1000 is { } watts and > 0 and < 2000 ? watts : null;
            DiskPercent = Value(_idle) is { } idle ? Math.Clamp(100 - idle, 0, 100) : null;
            DiskReadMBps = Value(_read) / 1048576;
            DiskWriteMBps = Value(_write) / 1048576;
        }

        ReadNetwork();
        if (GetDiskFreeSpaceExW(SystemDrive + "\\", out _, out ulong total, out ulong free))
        {
            DiskTotalGb = total / 1073741824.0;
            DiskUsedGb = (total - free) / 1073741824.0;
        }

        // The drive answers this one itself; every 5 s is plenty.
        if (Environment.TickCount64 >= _diskTempAt)
        {
            _diskTempAt = Environment.TickCount64 + 5000;
            _diskTemp = ReadDiskTemp();
        }
    }

    private static string SystemDrive => Environment.GetEnvironmentVariable("SystemDrive") is { Length: 2 } drive ? drive : "C:";

    private nint Add(string path) => PdhAddEnglishCounterW(_query, path, 0, out nint counter) == 0 ? counter : 0;

    private static double? Value(nint counter)
    {
        if (counter == 0)
        {
            return null;
        }

        CounterValue value;
        return PdhGetFormattedCounterValue(counter, PdhDouble, null, &value) == 0 && double.IsFinite(value.Value) ? value.Value : null;
    }

    /// <summary>All traffic of the real network cards, so a VPN on top of one is not counted twice.</summary>
    private void ReadNetwork()
    {
        byte* table = null;
        if (GetIfTable2(&table) != 0 || table is null)
        {
            return;
        }

        ulong down = 0, up = 0;
        int count = *(int*)table;
        for (int i = 0; i < count; i++)
        {
            byte* row = table + 8 + ((long)i * IfRowSize);
            bool hardware = (row[IfRowFlags] & 0b11) == 1; // a hardware interface that is not a filter over one
            if (hardware && *(uint*)(row + IfRowOperStatus) == 1)
            {
                down += *(ulong*)(row + IfRowInOctets);
                up += *(ulong*)(row + IfRowOutOctets);
            }
        }

        FreeMibTable(table);
        long now = Stopwatch.GetTimestamp();
        if (_lastNet != 0)
        {
            double seconds = Stopwatch.GetElapsedTime(_lastNet, now).TotalSeconds;
            // A card that went away takes its totals with it: no rate for that second.
            NetDownKBps = down >= _lastIn ? (down - _lastIn) / 1024.0 / seconds : null;
            NetUpKBps = up >= _lastOut ? (up - _lastOut) / 1024.0 / seconds : null;
        }

        (_lastIn, _lastOut, _lastNet) = (down, up, now);
    }

    // MIB_IF_ROW2 on x64.
    private const int IfRowSize = 1352, IfRowFlags = 1152, IfRowOperStatus = 1156, IfRowInOctets = 1208, IfRowOutOctets = 1280;

    private double? ReadDiskTemp()
    {
        if (!_diskTried)
        {
            _diskTried = true;
            // No access rights asked for: enough for a property query, and allowed for everybody. The volume says which
            // physical drive it is on, and only the drive answers for its temperature.
            using SafeFileHandle volume = CreateFileW(@"\\.\" + SystemDrive, 0, 3, 0, 3, 0, 0);
            uint* number = stackalloc uint[3]; // device type, device number, partition
            if (volume.IsInvalid || !DeviceIoControl(volume, 0x2D1080, null, 0, number, 12, out _, 0))
            {
                return null;
            }

            SafeFileHandle drive = CreateFileW(@"\\.\PhysicalDrive" + number[1].ToString(CultureInfo.InvariantCulture), 0, 3, 0, 3, 0, 0);
            if (drive.IsInvalid)
            {
                drive.Dispose();
                return null;
            }

            _disk = drive;
        }

        if (_disk is null)
        {
            return null;
        }

        uint* query = stackalloc uint[3] { 52 /* StorageDeviceTemperatureProperty */, 0, 0 };
        byte* reply = stackalloc byte[512];
        if (!DeviceIoControl(_disk, 0x2D1400, query, 12, reply, 512, out uint got, 0) || got < 32 || *(ushort*)(reply + 12) == 0)
        {
            return ReadNvmeTemp(_disk);
        }

        short temp = *(short*)(reply + 26);
        return temp is > 0 and < 150 ? temp : null;
    }

    /// <summary>
    /// The composite temperature of the NVMe health page (log 2), for drives whose driver does not answer the
    /// temperature query. The storage stack allows this page for everybody.
    /// </summary>
    private static double? ReadNvmeTemp(SafeFileHandle drive)
    {
        const int Header = 48, Page = 512;
        byte* buffer = stackalloc byte[Header + Page];
        new Span<byte>(buffer, Header + Page).Clear();
        uint* query = (uint*)buffer;
        query[0] = 50; // StorageDeviceProtocolSpecificProperty
        query[2] = 3; // ProtocolTypeNvme
        query[3] = 2; // NVMeDataTypeLogPage
        query[4] = 2; // SMART / health information
        query[6] = 40; // where the page starts after the protocol data
        query[7] = Page;
        return DeviceIoControl(drive, 0x2D1400, buffer, Header + Page, buffer, Header + Page, out uint got, 0) && got >= Header + 3
            ? NvmeTempFrom(new ReadOnlySpan<byte>(buffer + Header, Page))
            : null;
    }

    /// <summary>Bytes 1 and 2 of the health page: kelvin.</summary>
    internal static double? NvmeTempFrom(ReadOnlySpan<byte> page) =>
        BinaryPrimitives.ReadUInt16LittleEndian(page[1..]) is > 273 and < 423 and ushort kelvin ? kelvin - 273 : null;

    private static double? ReadBaseMhz()
    {
        using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        return key?.GetValue("~MHz") is int mhz and > 0 ? mhz : null;
    }

    private static double? ReadMemoryMhz()
    {
        const uint rsmb = 0x52534D42;
        uint size = GetSystemFirmwareTable(rsmb, 0, null, 0);
        if (size is 0 or > 1 << 20)
        {
            return null;
        }

        byte[] data = new byte[size];
        fixed (byte* p = data)
        {
            if (GetSystemFirmwareTable(rsmb, 0, p, size) != size)
            {
                return null;
            }
        }

        return MemoryMhzFrom(data);
    }

    /// <summary>The configured speed of the first memory module (SMBIOS type 17) in a raw firmware table.</summary>
    internal static double? MemoryMhzFrom(ReadOnlySpan<byte> table)
    {
        int at = 8; // RawSMBIOSData header
        while (at + 4 <= table.Length)
        {
            byte type = table[at], length = table[at + 1];
            if (length < 4 || type == 127)
            {
                break;
            }

            if (type == 17 && length >= 0x22 && at + 0x22 <= table.Length
                && BinaryPrimitives.ReadUInt16LittleEndian(table[(at + 0x20)..]) is > 0 and < 0xFFFF and ushort mhz)
            {
                return mhz;
            }

            // The strings after a structure end with two zero bytes.
            at += length;
            while (at + 1 < table.Length && (table[at] != 0 || table[at + 1] != 0))
            {
                at++;
            }

            at += 2;
        }

        return null;
    }

    public void Dispose()
    {
        if (_query != 0)
        {
            _ = PdhCloseQuery(_query);
            _query = 0;
        }

        _disk?.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterValue
    {
        public uint Status;
        public double Value;
    }

    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhOpenQueryW(string? source, nint user, out nint query);

    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhAddEnglishCounterW(nint query, string path, nint user, out nint counter);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhCollectQueryData(nint query);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhGetFormattedCounterValue(nint counter, uint format, uint* type, CounterValue* value);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhCloseQuery(nint query);

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetIfTable2(byte** table);

    [LibraryImport("iphlpapi.dll")]
    private static partial void FreeMibTable(void* table);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetSystemFirmwareTable(uint provider, uint id, byte* buffer, uint size);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceExW(string directory, out ulong available, out ulong total, out ulong free);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle device, uint code, void* input, uint inputSize, void* output, uint outputSize, out uint returned, nint overlapped);
}
