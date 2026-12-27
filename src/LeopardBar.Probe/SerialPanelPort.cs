using System.IO.Ports;
using LeopardBar.Sources.Panel;

namespace LeopardBar.Probe;

/// <summary>
/// The panel's CDC-ACM interface opened as a COM port, configured like the vendor app (2000000 baud, DTR on).
/// Probe-only transport. The agent uses <see cref="Win32SerialPort"/>: System.IO.Ports crashed the process on unplug.
/// </summary>
public sealed class SerialPanelPort : IDisposable
{
    private readonly SerialPort _port;

    public SerialPanelPort(string portName)
    {
        _port = new SerialPort(portName, 2_000_000)
        {
            DtrEnable = true,
            ReadTimeout = 200,
            WriteTimeout = 3000,
            ReadBufferSize = 64 * 1024,
            WriteBufferSize = 1024 * 1024,
        };
    }

    public string PortName => _port.PortName;

    public void Open()
    {
        _port.Open();
        _port.DiscardInBuffer();
    }

    /// <summary>Writes the whole buffer with one call.</summary>
    public void Write(ReadOnlySpan<byte> data) => _port.BaseStream.Write(data);

    public void Flush() => _port.BaseStream.Flush();

    /// <summary>Reads whatever arrives within <paramref name="timeoutMs"/>.</summary>
    public byte[] ReadAvailable(int timeoutMs)
    {
        var result = new List<byte>();
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        var buffer = new byte[4096];
        while (DateTime.UtcNow < deadline)
        {
            int available = _port.BytesToRead;
            if (available > 0)
            {
                int n = _port.Read(buffer, 0, Math.Min(buffer.Length, available));
                result.AddRange(buffer.AsSpan(0, n).ToArray());
            }
            else
            {
                Thread.Sleep(5);
            }
        }

        return [.. result];
    }

    public void Dispose()
    {
        if (_port.IsOpen)
        {
            _port.Close();
        }

        _port.Dispose();
    }

    /// <summary>Finds the panel's COM port (registry lookup, see <see cref="PanelLocator"/>).</summary>
    public static string? FindPortName() => PanelLocator.FindPortName();
}
