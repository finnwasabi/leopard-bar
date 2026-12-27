using System.IO.MemoryMappedFiles;
using LeopardBar.Core.Sensors;
using LeopardBar.Core.State;

namespace LeopardBar.Sources.Sensors;

/// <summary>
/// Sensor programs other than AIDA64 that can hand over their readings: HWiNFO (shared memory) and LibreHardwareMonitor
/// (its web server on this PC). Windows itself cannot read the CPU temperature without a kernel driver, so one of them
/// has to run for that. A program that is not there is looked for again only every 15 s.
/// </summary>
internal sealed class SensorPrograms : IDisposable
{
    private const string HwInfoMap = @"Global\HWiNFO_SENS_SM2";
    private static readonly Uri LibreUrl = new("http://127.0.0.1:8085/data.json");
    private const int RetryMs = 15_000;

    private readonly CancellationTokenSource _stop = new();
    private HttpClient? _http;
    private long _hwInfoAt, _libreAt;
    private int _libreBusy;
    private volatile SystemSnapshot? _libre;

    public SystemSnapshot? Read() => HwInfo() ?? Libre();

    private SystemSnapshot? HwInfo()
    {
        if (Environment.TickCount64 < _hwInfoAt)
        {
            return null;
        }

        try
        {
            using var map = MemoryMappedFile.OpenExisting(HwInfoMap, MemoryMappedFileRights.Read);
            using MemoryMappedViewStream view = map.CreateViewStream(0, 0, MemoryMappedFileAccess.Read);
            byte[] block = new byte[Math.Min(view.Length, 8 << 20)];
            int got = view.ReadAtLeast(block, block.Length, throwOnEndOfStream: false);
            List<NamedReading> readings = HwInfoParser.Parse(block.AsSpan(0, got));
            if (readings.Count > 0)
            {
                return NamedReadingMapper.Map("hwinfo", readings);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not running, or its shared memory is off.
        }

        _hwInfoAt = Environment.TickCount64 + RetryMs;
        return null;
    }

    /// <summary>The last answer; a new one is asked for in the background, so a slow server never holds up the other sensors.</summary>
    private SystemSnapshot? Libre()
    {
        if (Environment.TickCount64 >= _libreAt && Interlocked.Exchange(ref _libreBusy, 1) == 0)
        {
            _ = AskLibreAsync();
        }

        return _libre;
    }

    private async Task AskLibreAsync()
    {
        try
        {
            _http ??= new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(3),
                MaxResponseContentBufferSize = 4 << 20,
            };
            string json = await _http.GetStringAsync(LibreUrl, _stop.Token).ConfigureAwait(false);
            List<NamedReading> readings = LibreHardwareParser.Parse(json);
            _libre = readings.Count > 0 ? NamedReadingMapper.Map("librehardwaremonitor", readings) : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Not running, its web server is off, or something else answers on that port.
            _libre = null;
        }

        _libreAt = Environment.TickCount64 + (_libre is null ? RetryMs : 0);
        Interlocked.Exchange(ref _libreBusy, 0);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _http?.Dispose();
    }
}
