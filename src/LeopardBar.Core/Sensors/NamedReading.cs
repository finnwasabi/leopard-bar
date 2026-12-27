using LeopardBar.Core.State;

namespace LeopardBar.Core.Sensors;

public enum ReadingKind
{
    Other,
    Temperature,
    Voltage,
    Fan,
    Power,
    Clock,
    Load,
    Memory,
}

/// <summary>One reading of a sensor program: the device it belongs to, its label, its kind and its value in the program's unit.</summary>
public readonly record struct NamedReading(string Device, string Label, ReadingKind Kind, double Value);

/// <summary>
/// Maps readings that are known by name (HWiNFO, LibreHardwareMonitor) to a <see cref="SystemSnapshot"/>. For each value
/// the labels are tried in order, and the first match wins, so a package sensor is preferred over a single core.
/// </summary>
public static class NamedReadingMapper
{
    private static readonly string[] GpuWords = ["GPU", "Radeon", "GeForce", "Intel Arc", "Intel(R) Arc", "Graphics"];

    public static SystemSnapshot Map(string source, IReadOnlyList<NamedReading> readings)
    {
        ArgumentNullException.ThrowIfNull(readings);

        // Two GPUs: the discrete one reports a hotspot or a fan. Take the device with the most readings.
        string? gpu = readings.Where(r => IsGpu(r.Device)).GroupBy(r => r.Device).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
        List<NamedReading> g = [.. readings.Where(r => r.Device == gpu)];
        List<NamedReading> rest = [.. readings.Where(r => !IsGpu(r.Device))];

        return new SystemSnapshot
        {
            Source = source,
            CpuTempC = Pick(rest, ReadingKind.Temperature, "CPU (Tctl/Tdie)", "Core (Tctl/Tdie)", "CPU Package", "CPU Die (average)", "Core Max", "CPU"),
            CpuPowerW = Pick(rest, ReadingKind.Power, "CPU Package Power", "CPU Package", "Package"),
            CpuVoltage = Pick(rest, ReadingKind.Voltage, "CPU Core Voltage (SVI2 TFN)", "CPU Core Voltage (SVI3 TFN)", "Core (SVI2 TFN)", "CPU Core", "Vcore"),
            GpuPercent = Pick(g, ReadingKind.Load, "GPU Utilization", "GPU Core Load", "GPU Core"),
            GpuTempC = Pick(g, ReadingKind.Temperature, "GPU Temperature", "GPU Core"),
            GpuHotspotC = Pick(g, ReadingKind.Temperature, "GPU Hot Spot Temperature", "GPU Hot Spot"),
            GpuPowerW = Pick(g, ReadingKind.Power, "Total Board Power (TBP)", "GPU Power", "GPU ASIC Power", "GPU Package", "GPU Core"),
            GpuClockMhz = Pick(g, ReadingKind.Clock, "GPU Clock", "GPU Core"),
            GpuVoltage = Pick(g, ReadingKind.Voltage, "GPU Core Voltage", "GPU Core Voltage (VDDCR_GFX)", "GPU Core"),
            GpuFanRpm = Pick(g, ReadingKind.Fan, "GPU Fan", "GPU Fan 1"),
            DiskTempC = Pick(rest, ReadingKind.Temperature, "Drive Temperature", "Composite Temperature", "Temperature"),
            BoardTempC = Pick(rest, ReadingKind.Temperature, "Motherboard", "System"),
            PumpRpm = Pick(rest, ReadingKind.Fan, "Pump", "AIO Pump", "W_PUMP+", "Water Pump", "Pump Fan"),
            ChassisFanRpm = Pick(rest, ReadingKind.Fan, "Chassis1", "Chassis Fan 1", "System 1", "System Fan #1", "Chassis Fan #1", "Fan #2"),
        };
    }

    private static bool IsGpu(string device) => GpuWords.Any(w => device.Contains(w, StringComparison.OrdinalIgnoreCase))
        && !device.StartsWith("CPU", StringComparison.OrdinalIgnoreCase)
        && !device.Contains("with Radeon", StringComparison.OrdinalIgnoreCase); // "AMD Ryzen 7 5700G with Radeon Graphics" is the CPU

    private static double? Pick(List<NamedReading> readings, ReadingKind kind, params ReadOnlySpan<string> labels)
    {
        foreach (string label in labels)
        {
            foreach (NamedReading r in readings)
            {
                // A stopped fan is a reading; 0 degrees, watts or volts is a sensor that is not connected.
                if (r.Kind == kind && r.Label.Equals(label, StringComparison.OrdinalIgnoreCase) && (r.Value > 0 || kind is ReadingKind.Fan or ReadingKind.Load))
                {
                    return r.Value;
                }
            }
        }

        return null;
    }
}
