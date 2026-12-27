using System.Diagnostics;
using LeopardBar.Core.State;

namespace LeopardBar.Sources.Sensors;

/// <summary>
/// Top processes by CPU since the previous call, grouped by process name (Chrome's many processes count as one).
/// Processes the user may not inspect (system, other sessions, protected games) are skipped.
/// </summary>
public sealed class ProcessMonitor
{
    private readonly Dictionary<int, TimeSpan> _lastCpu = [];
    private long _lastStamp;

    public List<ProcessUsage> Read(int top = 5)
    {
        long now = Stopwatch.GetTimestamp();
        double wallMs = _lastStamp == 0 ? 0 : Stopwatch.GetElapsedTime(_lastStamp, now).TotalMilliseconds;
        _lastStamp = now;
        var cpuByName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var memByName = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<int>();
        Process[] all = Process.GetProcesses();
        try
        {
            foreach (Process p in all)
            {
                try
                {
                    if (p.Id is 0 or 4)
                    {
                        continue;
                    }

                    TimeSpan cpu = p.TotalProcessorTime;
                    seen.Add(p.Id);
                    double delta = _lastCpu.TryGetValue(p.Id, out TimeSpan before) ? (cpu - before).TotalMilliseconds : 0;
                    _lastCpu[p.Id] = cpu;
                    string name = p.ProcessName;
                    cpuByName[name] = cpuByName.GetValueOrDefault(name) + Math.Max(0, delta);
                    memByName[name] = memByName.GetValueOrDefault(name) + p.WorkingSet64;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    // Access denied or the process exited.
                }
            }
        }
        finally
        {
            foreach (Process p in all)
            {
                p.Dispose();
            }
        }

        foreach (int id in _lastCpu.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            _lastCpu.Remove(id);
        }

        if (wallMs <= 0)
        {
            return [];
        }

        double scale = 100.0 / (wallMs * Environment.ProcessorCount);
        return [.. cpuByName
            .Select(kv => new ProcessUsage(kv.Key, Math.Round(kv.Value * scale, 1), memByName[kv.Key] / 1048576))
            .OrderByDescending(p => p.CpuPercent)
            .ThenByDescending(p => p.WorkingSetMb)
            .Take(top)];
    }
}
