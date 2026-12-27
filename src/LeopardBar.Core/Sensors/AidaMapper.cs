using System.Globalization;
using LeopardBar.Core.State;

namespace LeopardBar.Core.Sensors;

/// <summary>
/// Maps AIDA64 sensor ids to <see cref="SystemSnapshot"/>. Ids checked against a real AIDA64:
/// SCPUUTI, TCPU, SCPUCLK, PCPUPKG, SGPU1UTI, TGPU1, TGPU1HOT, SGPU1CLK, PGPU1,
/// SGPU1USEDDEMEM, SMEMUTI, SUSEDMEM, and SNICnDLRATE / SNICnULRATE (KB/s) for every network adapter.
/// </summary>
public static class AidaMapper
{
    public static SystemSnapshot Map(IReadOnlyList<AidaReading> readings)
    {
        ArgumentNullException.ThrowIfNull(readings);
        var byId = new Dictionary<string, string>(readings.Count, StringComparer.Ordinal);
        double down = 0;
        double up = 0;
        bool anyNet = false;
        foreach (AidaReading r in readings)
        {
            byId[r.Id] = r.Value;
            if (r.Id.StartsWith("SNIC", StringComparison.Ordinal) && TryNumber(r.Value, out double rate))
            {
                if (r.Id.EndsWith("DLRATE", StringComparison.Ordinal))
                {
                    down += rate;
                    anyNet = true;
                }
                else if (r.Id.EndsWith("ULRATE", StringComparison.Ordinal))
                {
                    up += rate;
                    anyNet = true;
                }
            }
        }

        return new SystemSnapshot
        {
            Source = "aida",
            CpuPercent = Get(byId, "SCPUUTI"),
            CpuTempC = Get(byId, "TCPU"),
            CpuClockMhz = Get(byId, "SCPUCLK"),
            CpuPowerW = Get(byId, "PCPUPKG"),
            GpuPercent = Get(byId, "SGPU1UTI"),
            GpuTempC = Get(byId, "TGPU1"),
            GpuHotspotC = Get(byId, "TGPU1HOT"),
            GpuClockMhz = Get(byId, "SGPU1CLK"),
            GpuPowerW = Get(byId, "PGPU1"),
            GpuMemoryUsedMb = Get(byId, "SGPU1USEDDEMEM"),
            RamPercent = Get(byId, "SMEMUTI"),
            RamUsedMb = Get(byId, "SUSEDMEM"),
            NetDownKBps = anyNet ? down : null,
            NetUpKBps = anyNet ? up : null,
            CpuVoltage = Get(byId, "VCPU"),
            GpuVoltage = Get(byId, "VGPU1"),
            GpuFanRpm = Get(byId, "FGPU1"),
            MemClockMhz = MemorySpeed(byId),
            DiskPercent = Get(byId, "SDSK1ACT"),
            DiskReadMBps = Get(byId, "SDSK1READSPD"),
            DiskWriteMBps = Get(byId, "SDSK1WRITESPD"),
            DiskTempC = Get(byId, "THDD1"),
            DiskUsedGb = Get(byId, "SDRVCUSEDSPC"),
            DiskTotalGb = Get(byId, "SDRVCUSEDSPC") is { } used && Get(byId, "SDRVCUTI") is { } pct and > 0 ? used * 100 / pct : null,
            BoardTempC = Get(byId, "TMOBO"),
            PumpRpm = Get(byId, "FWPUMP"),
            ChassisFanRpm = Get(byId, "FCHA3"),
        };
    }

    /// <summary>"DDR4-3166" to 3166.</summary>
    private static double? MemorySpeed(Dictionary<string, string> byId)
    {
        if (!byId.TryGetValue("SMEMSPEED", out string? v))
        {
            return null;
        }

        int dash = v.LastIndexOf('-');
        return TryNumber(dash >= 0 ? v[(dash + 1)..] : v, out double d) ? d : null;
    }

    private static double? Get(Dictionary<string, string> byId, string id) =>
        byId.TryGetValue(id, out string? v) && TryNumber(v, out double d) ? d : null;

    private static bool TryNumber(string value, out double result) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result);
}
