using System.Runtime.InteropServices;
using Microsoft.Win32;
using LeopardBar.Core.Sensors;
using LeopardBar.Core.State;
using LeopardBar.Sources.Aida;

namespace LeopardBar.Sources.Sensors;

/// <summary>
/// System readings. A sensor program (AIDA64, HWiNFO or LibreHardwareMonitor) is read when one runs; Windows fills in
/// every value it can give by itself: CPU and memory load, clock, CPU power, GPU, disk and network, with the graphics
/// driver's own library for GPU power and hotspot. Only the CPU temperature, board fans and voltages need a program. There is no kernel driver, so
/// nothing can clash with an anti-cheat or with memory integrity.
/// </summary>
/// <param name="readPrograms">False leaves the sensor programs out, for measuring what Windows gives alone.</param>
public sealed partial class SystemSensors(bool readPrograms = true) : IDisposable
{
    private ulong _lastIdle;
    private ulong _lastTotal;
    private readonly GpuKernelStats _gpu = new();
    private readonly GpuVendorStats _vendor = new();
    private GpuVendorReading _vendorReading;
    private uint _reads;
    private readonly WindowsStats _windows = new();
    private readonly SensorPrograms _programs = new();
    private readonly string? _cpuName = ReadCpuName();
    private readonly string? _gpuName = ReadGpuName();

    /// <summary>Reads once. Values a sensor program gives win over the ones from Windows.</summary>
    public SystemSnapshot Read()
    {
        SystemSnapshot s = (readPrograms ? ReadAida() ?? _programs.Read() : null) ?? new SystemSnapshot { Source = "windows" };
        double? ram = MemoryStatus(out double usedMb, out double totalMb);
        double? cpu = CpuPercent();
        _windows.Refresh();

        // Skipped when a program already gives all of it.
        bool complete = s is { GpuPercent: not null, GpuMemoryUsedMb: not null, GpuTempC: not null, GpuFanRpm: not null, GpuClockMhz: not null, GpuPowerW: not null };
        GpuReading gpu = complete ? default : _gpu.Read();
        if (complete)
        {
            _vendorReading = default;
        }
        else if (_reads++ % 2 == 0) // the card itself answers, which takes a moment
        {
            _vendorReading = _gpu.Bus is { } bus ? _vendor.Read(bus) : default;
        }

        GpuVendorReading vendor = _vendorReading;
        return s with
        {
            CpuName = _cpuName,
            GpuName = _gpuName,
            CpuPercent = s.CpuPercent ?? cpu,
            CpuClockMhz = s.CpuClockMhz ?? _windows.CpuClockMhz,
            CpuPowerW = s.CpuPowerW ?? _windows.CpuPowerW,
            CpuTempC = s.CpuTempC ?? vendor.CpuTempC,
            RamPercent = s.RamPercent ?? ram,
            RamUsedMb = s.RamUsedMb ?? usedMb,
            RamTotalMb = totalMb,
            MemClockMhz = s.MemClockMhz ?? _windows.MemoryMhz,
            GpuPercent = s.GpuPercent ?? gpu.UsagePercent,
            GpuTempC = s.GpuTempC ?? gpu.TempC ?? vendor.TempC,
            GpuClockMhz = s.GpuClockMhz ?? vendor.ClockMhz ?? gpu.ClockMhz,
            GpuPowerW = s.GpuPowerW ?? vendor.PowerW,
            GpuHotspotC = s.GpuHotspotC ?? vendor.HotspotC,
            GpuVoltage = s.GpuVoltage ?? vendor.Voltage,
            GpuFanRpm = s.GpuFanRpm ?? gpu.FanRpm ?? vendor.FanRpm,
            GpuMemoryUsedMb = s.GpuMemoryUsedMb ?? gpu.MemoryUsedMb,
            DiskPercent = s.DiskPercent ?? _windows.DiskPercent,
            DiskReadMBps = s.DiskReadMBps ?? _windows.DiskReadMBps,
            DiskWriteMBps = s.DiskWriteMBps ?? _windows.DiskWriteMBps,
            DiskTempC = s.DiskTempC ?? _windows.DiskTempC,
            DiskUsedGb = s.DiskUsedGb ?? _windows.DiskUsedGb,
            DiskTotalGb = s.DiskTotalGb ?? _windows.DiskTotalGb,
            NetDownKBps = s.NetDownKBps ?? _windows.NetDownKBps,
            NetUpKBps = s.NetUpKBps ?? _windows.NetUpKBps,
        };
    }

    private static SystemSnapshot? ReadAida() =>
        AidaSharedMemory.TryRead() is { } text && AidaParser.Parse(text) is { Count: > 0 } readings ? AidaMapper.Map(readings) : null;

    public void Dispose()
    {
        _gpu.Dispose();
        _vendor.Dispose();
        _windows.Dispose();
        _programs.Dispose();
    }

    private double? CpuPercent()
    {
        if (!GetSystemTimes(out ulong idle, out ulong kernel, out ulong user))
        {
            return null;
        }

        ulong total = kernel + user; // kernel time includes idle time
        double? pct = null;
        if (_lastTotal != 0 && total > _lastTotal)
        {
            double busy = (total - _lastTotal) - (idle - _lastIdle);
            pct = Math.Clamp(busy / (total - _lastTotal) * 100, 0, 100);
        }

        _lastIdle = idle;
        _lastTotal = total;
        return pct;
    }

    private static double? MemoryStatus(out double usedMb, out double totalMb)
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status))
        {
            usedMb = 0;
            totalMb = 0;
            return null;
        }

        usedMb = (status.TotalPhys - status.AvailPhys) / 1048576.0;
        totalMb = status.TotalPhys / 1048576.0;
        return status.MemoryLoad;
    }

    private static string? ReadCpuName()
    {
        using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        return key?.GetValue("ProcessorNameString") is string name ? ShortCpuName(name) : null;
    }

    /// <summary>"AMD Ryzen 7 5700X3D 8-Core Processor" as people say it: "AMD Ryzen 7 5700X3D".</summary>
    public static string ShortCpuName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string s = name.Replace("(R)", string.Empty, StringComparison.OrdinalIgnoreCase).Replace("(TM)", string.Empty, StringComparison.OrdinalIgnoreCase);
        foreach (string tail in new[] { " with Radeon", " CPU @", " @ ", " w/ Radeon" })
        {
            int at = s.IndexOf(tail, StringComparison.OrdinalIgnoreCase);
            s = at > 0 ? s[..at] : s;
        }

        string[] words = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.Where(w => !w.EndsWith("-Core", StringComparison.OrdinalIgnoreCase) && !w.Equals("Processor", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>First display adapter that is not the Microsoft basic driver.</summary>
    private static string? ReadGpuName()
    {
        using RegistryKey? cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        if (cls is null)
        {
            return null;
        }

        foreach (string sub in cls.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsDigit)).Order(StringComparer.Ordinal))
        {
            try
            {
                using RegistryKey? k = cls.OpenSubKey(sub);
                if (k?.GetValue("DriverDesc") is string desc && !desc.Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
                {
                    return desc.Trim();
                }
            }
            catch (System.Security.SecurityException)
            {
                // Some adapter keys are not readable without admin; skip them.
            }
        }

        return null;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }
}
