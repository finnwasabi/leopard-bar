using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LeopardBar.Sources.Sensors;

/// <summary>Values only the maker's own library gives. Null means the card does not report it.</summary>
public readonly record struct GpuVendorReading(
    double? PowerW, double? HotspotC, double? Voltage, double? FanRpm, double? TempC, double? ClockMhz, double? CpuTempC);

/// <summary>
/// Power, hotspot, voltage and a stopped fan from the library the graphics driver installs: ADL for AMD
/// (<c>atiadlxx.dll</c>) and NVML for NVIDIA (<c>nvml.dll</c>). Both run in user mode, without administrator rights and
/// without a driver of ours. Only System32 is searched, so nothing beside the program or in PATH can be loaded instead.
/// Read-only: no function that changes a clock, a fan or a limit is ever looked up.
/// </summary>
public sealed unsafe class GpuVendorStats : IDisposable
{
    private const int AdapterInfoSize = 1572, AdapterIndexAt = 4, AdapterBusAt = 264, MaxSensors = 256;

    private nint _library;
    private uint _bus = uint.MaxValue;
    private long _retryAt;

    // AMD
    private nint _adl;
    private int _adlAdapter = -1;
    private delegate* unmanaged<nint, int, int*, int> _adlQuery;
    private delegate* unmanaged<nint, int> _adlDestroy;

    // NVIDIA
    private nint _nvmlDevice;
    private delegate* unmanaged<nint, uint*, int> _nvmlPower;
    private delegate* unmanaged<int> _nvmlShutdown;

    /// <summary>Reads the card on PCI bus <paramref name="bus"/>. An Intel card, or a driver without the library, gives nothing.</summary>
    public GpuVendorReading Read(uint bus)
    {
        if (bus != _bus)
        {
            Close();
            _bus = bus;
            _retryAt = 0;
        }

        if (_library == 0 && !Open())
        {
            return default;
        }

        if (_nvmlDevice != 0)
        {
            uint milliwatts;
            int status = _nvmlPower(_nvmlDevice, &milliwatts);
            if (status is 0)
            {
                return new GpuVendorReading { PowerW = milliwatts / 1000.0 };
            }

            if (status is not 3) // 3: this card has no power sensor, which will not change
            {
                Close();
            }

            return default;
        }

        int* log = stackalloc int[1 + (MaxSensors * 2)];
        new Span<int>(log, 1 + (MaxSensors * 2)).Clear();
        log[0] = sizeof(int) * (1 + (MaxSensors * 2));
        if (_adlQuery(_adl, _adlAdapter, log) != 0)
        {
            Close(); // the driver was reset or updated
            return default;
        }

        return FromAdl(new ReadOnlySpan<int>(log + 1, MaxSensors * 2));
    }

    /// <summary>ADLPMLogDataOutput: pairs of (supported, value), indexed by ADL_PMLOG_SENSORS.</summary>
    internal static GpuVendorReading FromAdl(ReadOnlySpan<int> sensors)
    {
        return new GpuVendorReading(
            PowerW: Pick(sensors, 73, 1, 2000) ?? Pick(sensors, 23, 1, 2000), // the whole board, else the chip
            HotspotC: Pick(sensors, 27, 1, 150),
            Voltage: Pick(sensors, 21, 1, 3000) / 1000.0,
            FanRpm: Pick(sensors, 14, 0, 20000), // 0 is a stopped fan
            TempC: Pick(sensors, 8, 1, 150),
            ClockMhz: Pick(sensors, 1, 0, 10000),
            CpuTempC: Pick(sensors, 32, 1, 120)); // processors with Radeon graphics

        static double? Pick(ReadOnlySpan<int> s, int id, int min, int max) =>
            s[id * 2] != 0 && s[(id * 2) + 1] >= min && s[(id * 2) + 1] <= max ? s[(id * 2) + 1] : null;
    }

    private bool Open()
    {
        if (Environment.TickCount64 < _retryAt)
        {
            return false;
        }

        _retryAt = Environment.TickCount64 + 30_000;
        if (OpenAdl() || OpenNvml())
        {
            return true;
        }

        Close();
        return false;
    }

    private bool OpenAdl()
    {
        if (!Load("atiadlxx.dll")
            || !Find("ADL2_Main_Control_Create", out nint create) || !Find("ADL2_Main_Control_Destroy", out nint destroy)
            || !Find("ADL2_Adapter_NumberOfAdapters_Get", out nint count) || !Find("ADL2_Adapter_AdapterInfo_Get", out nint info)
            || !Find("ADL2_New_QueryPMLogData_Get", out nint query))
        {
            Close();
            return false;
        }

        nint context;
        if (((delegate* unmanaged<delegate* unmanaged[Stdcall]<int, void*>, int, nint*, int>)create)(&Allocate, 1, &context) != 0)
        {
            Close();
            return false;
        }

        _adl = context;
        _adlDestroy = (delegate* unmanaged<nint, int>)destroy;
        _adlQuery = (delegate* unmanaged<nint, int, int*, int>)query;
        int adapters;
        if (((delegate* unmanaged<nint, int*, int>)count)(_adl, &adapters) == 0 && adapters is > 0 and < 256)
        {
            byte[] list = new byte[adapters * AdapterInfoSize];
            fixed (byte* p = list)
            {
                if (((delegate* unmanaged<nint, byte*, int, int>)info)(_adl, p, list.Length) == 0)
                {
                    // One card is listed once per display output; any of its entries answers for the card.
                    for (int i = 0; i < adapters && _adlAdapter < 0; i++)
                    {
                        byte* entry = p + (i * AdapterInfoSize);
                        _adlAdapter = *(int*)(entry + AdapterBusAt) == _bus ? *(int*)(entry + AdapterIndexAt) : -1;
                    }
                }
            }
        }

        if (_adlAdapter < 0)
        {
            Close();
            return false;
        }

        return true;
    }

    private bool OpenNvml()
    {
        if (!Load("nvml.dll") || !Find("nvmlInit_v2", out nint init) || !Find("nvmlShutdown", out nint shutdown)
            || !Find("nvmlDeviceGetHandleByPciBusId_v2", out nint byBus) || !Find("nvmlDeviceGetPowerUsage", out nint power)
            || ((delegate* unmanaged<int>)init)() != 0)
        {
            Close();
            return false;
        }

        _nvmlShutdown = (delegate* unmanaged<int>)shutdown;
        _nvmlPower = (delegate* unmanaged<nint, uint*, int>)power;
        nint device;
        fixed (byte* id = System.Text.Encoding.ASCII.GetBytes($"00000000:{_bus:X2}:00.0\0"))
        {
            if (((delegate* unmanaged<byte*, nint*, int>)byBus)(id, &device) != 0)
            {
                Close();
                return false;
            }
        }

        _nvmlDevice = device;
        return true;
    }

    private bool Load(string name) =>
        NativeLibrary.TryLoad(name, typeof(GpuVendorStats).Assembly, DllImportSearchPath.System32, out _library);

    private bool Find(string name, out nint address) => NativeLibrary.TryGetExport(_library, name, out address);

    /// <summary>ADL asks its caller for memory. The functions used here fill buffers of ours, so it stays unused.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void* Allocate(int size) => NativeMemory.Alloc((nuint)Math.Max(size, 0));

    private void Close()
    {
        if (_adl != 0)
        {
            _ = _adlDestroy(_adl);
        }

        if (_nvmlShutdown is not null)
        {
            _ = _nvmlShutdown();
        }

        if (_library != 0)
        {
            NativeLibrary.Free(_library);
        }

        (_library, _adl, _adlAdapter, _nvmlDevice) = (0, 0, -1, 0);
        _adlQuery = null;
        _adlDestroy = null;
        _nvmlPower = null;
        _nvmlShutdown = null;
    }

    public void Dispose() => Close();
}
