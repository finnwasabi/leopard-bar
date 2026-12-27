using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LeopardBar.Sources.Sensors;

/// <summary>What the graphics kernel reports about one adapter. Null means this driver does not provide the value.</summary>
public readonly record struct GpuReading(double? UsagePercent, double? MemoryUsedMb, double? TempC, double? FanRpm, double? ClockMhz);

/// <summary>
/// GPU load, memory, temperature, fan and clock from the Windows graphics kernel (<c>D3DKMT*</c> in gdi32), the source
/// Task Manager uses. Works for AMD, NVIDIA and Intel without a vendor library, a driver of our own or administrator
/// rights. The adapter with the most dedicated memory is read, so a laptop shows its discrete GPU.
/// </summary>
public sealed unsafe partial class GpuKernelStats : IDisposable
{
    private const uint QueryNodePerfData = 61, QueryAdapterPerfData = 62, QuerySegmentSize = 3, QueryAdapterType = 15, QueryAdapterAddress = 6;
    private const uint StatisticsAdapter = 0, StatisticsSegment = 3, StatisticsNode = 5;
    private const uint RenderSupported = 1, SoftwareDevice = 4;
    private const int MaxAdapters = 32, MaxNodes = 64, MaxSegments = 32;

    private readonly long[] _lastRunning = new long[MaxNodes];
    private long _lastTicks;
    private uint _adapter;
    private Luid _luid;
    private uint _nodes;
    private uint? _bus;
    private uint _segments;
    private long _retryAt;
    private uint _slow;
    private double? _temp, _fan, _clock;

    /// <summary>PCI bus of the card that is read, null before the first read. Finds the same card in the maker's library.</summary>
    public uint? Bus => _adapter == 0 ? null : _bus;

    /// <summary>Reads once (a few dozen microseconds). Usage needs two reads, so the first returns none.</summary>
    public GpuReading Read()
    {
        if (_adapter == 0 && !Open())
        {
            return default;
        }

        double? usage = Usage(out bool alive);
        if (!alive)
        {
            // The driver was reset or updated: the handle is dead. Open the adapter again on the next read.
            Close();
            return default;
        }

        // The driver asks the card itself for these, which takes milliseconds: every other read is enough.
        if (_slow++ % 2 == 0)
        {
            AdapterPerfData perf = default;
            bool ok = Query(QueryAdapterPerfData, &perf, sizeof(AdapterPerfData));
            _temp = ok && perf.Temperature is > 0 and < 2000 ? perf.Temperature / 10.0 : null;
            _fan = ok && perf.FanRpm is > 0 and < 20000 ? perf.FanRpm : null;
            NodePerfData node = default;
            _clock = Query(QueryNodePerfData, &node, sizeof(NodePerfData)) && node.Frequency is > 0 and < 10_000_000_000 ? node.Frequency / 1e6 : null;
        }

        return new GpuReading(usage, MemoryMb(), _temp, _fan, _clock);
    }

    /// <summary>The busiest engine since the last read, like the number Task Manager shows.</summary>
    private double? Usage(out bool alive)
    {
        long now = Stopwatch.GetTimestamp();
        double elapsed = _lastTicks == 0 ? 0 : Stopwatch.GetElapsedTime(_lastTicks, now).Ticks;
        double busiest = 0;
        alive = true;
        for (uint i = 0; i < _nodes; i++)
        {
            QueryStatistics q = new() { Type = StatisticsNode, Luid = _luid, Input = i };
            if (D3DKMTQueryStatistics(&q) != 0)
            {
                alive = false;
                return null;
            }

            long running = *(long*)q.Result; // 100 ns units, as TimeSpan ticks
            if (elapsed > 0)
            {
                busiest = Math.Max(busiest, (running - _lastRunning[i]) / elapsed * 100);
            }

            _lastRunning[i] = running;
        }

        _lastTicks = now;
        return elapsed > 0 ? Math.Clamp(busiest, 0, 100) : null;
    }

    private double? MemoryMb()
    {
        ulong resident = 0;
        bool any = false;
        for (uint i = 0; i < _segments; i++)
        {
            QueryStatistics q = new() { Type = StatisticsSegment, Luid = _luid, Input = i };
            if (D3DKMTQueryStatistics(&q) != 0)
            {
                return null;
            }

            // CommitLimit, BytesCommitted, BytesResident, (evicted, two counts), Aperture. Aperture segments are system memory.
            if (*(uint*)(q.Result + 40) == 0)
            {
                resident += *(ulong*)(q.Result + 16);
                any = true;
            }
        }

        return any ? resident / 1048576.0 : null;
    }

    private bool Open()
    {
        if (Environment.TickCount64 < _retryAt)
        {
            return false;
        }

        _retryAt = Environment.TickCount64 + 10_000;
        AdapterInfo* list = stackalloc AdapterInfo[MaxAdapters];
        EnumAdapters all = new() { Count = MaxAdapters, Adapters = list };
        if (D3DKMTEnumAdapters2(&all) != 0)
        {
            return false;
        }

        ulong best = 0;
        for (int i = 0; i < all.Count; i++)
        {
            uint handle = list[i].Handle;
            uint type = 0;
            SegmentSize size = default;
            bool usable = Query(handle, QueryAdapterType, &type, sizeof(uint)) && (type & RenderSupported) != 0 && (type & SoftwareDevice) == 0
                && Query(handle, QuerySegmentSize, &size, sizeof(SegmentSize));

            // An integrated GPU may report no dedicated memory; it still counts when there is nothing better.
            ulong score = usable ? size.DedicatedVideo + 1 : 0;
            if (score > best)
            {
                CloseHandle(_adapter);
                best = score;
                _adapter = handle;
                _luid = list[i].Luid;
            }
            else
            {
                CloseHandle(handle);
            }
        }

        if (_adapter == 0)
        {
            return false;
        }

        QueryStatistics q = new() { Type = StatisticsAdapter, Luid = _luid };
        if (D3DKMTQueryStatistics(&q) != 0)
        {
            Close();
            return false;
        }

        _segments = Math.Min(*(uint*)q.Result, MaxSegments);
        _nodes = Math.Min(*(uint*)(q.Result + 4), MaxNodes);
        uint* address = stackalloc uint[3]; // bus, device, function
        _bus = Query(QueryAdapterAddress, address, 12) && address[0] < 256 ? address[0] : null;
        _lastTicks = 0;
        return true;
    }

    private bool Query(uint type, void* data, int size) => Query(_adapter, type, data, size);

    private static bool Query(uint adapter, uint type, void* data, int size)
    {
        QueryAdapterInfo q = new() { Adapter = adapter, Type = type, Data = data, Size = (uint)size };
        return D3DKMTQueryAdapterInfo(&q) == 0;
    }

    private static void CloseHandle(uint handle)
    {
        if (handle != 0)
        {
            _ = D3DKMTCloseAdapter(&handle);
        }
    }

    private void Close()
    {
        CloseHandle(_adapter);
        _adapter = 0;
    }

    public void Dispose() => Close();

    [LibraryImport("gdi32.dll")]
    private static partial int D3DKMTEnumAdapters2(EnumAdapters* adapters);

    [LibraryImport("gdi32.dll")]
    private static partial int D3DKMTCloseAdapter(uint* adapter);

    [LibraryImport("gdi32.dll")]
    private static partial int D3DKMTQueryAdapterInfo(QueryAdapterInfo* query);

    [LibraryImport("gdi32.dll")]
    private static partial int D3DKMTQueryStatistics(QueryStatistics* query);

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint Low;
        public int High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterInfo
    {
        public uint Handle;
        public Luid Luid;
        public uint Sources;
        public int PrecisePresent;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EnumAdapters
    {
        public uint Count;
        public AdapterInfo* Adapters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryAdapterInfo
    {
        public uint Adapter;
        public uint Type;
        public void* Data;
        public uint Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SegmentSize
    {
        public ulong DedicatedVideo;
        public ulong DedicatedSystem;
        public ulong SharedSystem;
    }

    /// <summary>D3DKMT_ADAPTER_PERFDATA: temperature in tenths of a degree.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterPerfData
    {
        public uint PhysicalAdapter;
        public ulong MemoryFrequency;
        public ulong MaxMemoryFrequency;
        public ulong MaxMemoryFrequencyOc;
        public ulong MemoryBandwidth;
        public ulong PcieBandwidth;
        public uint FanRpm;
        public uint Power;
        public uint Temperature;
        public byte PowerStateOverride;
    }

    /// <summary>D3DKMT_NODE_PERFDATA of engine 0 (3D): frequency in Hz.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct NodePerfData
    {
        public uint Node;
        public uint PhysicalAdapter;
        public ulong Frequency;
        public ulong MaxFrequency;
        public ulong MaxFrequencyOc;
        public uint Voltage;
        public uint VoltageMax;
        public uint VoltageMaxOc;
        public ulong MaxTransitionLatency;
    }

    /// <summary>D3DKMT_QUERYSTATISTICS, 808 bytes on x64: the result union, then the node or segment asked for.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 808)]
    private struct QueryStatistics
    {
        [FieldOffset(0)]
        public uint Type;

        [FieldOffset(4)]
        public Luid Luid;

        [FieldOffset(16)]
        public nint Process;

        [FieldOffset(24)]
        public fixed byte Result[776];

        [FieldOffset(800)]
        public uint Input;
    }
}
