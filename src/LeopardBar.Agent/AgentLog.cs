using System.Globalization;
using System.Text;

namespace LeopardBar.Agent;

/// <summary>Append-only log in <c>%LOCALAPPDATA%\LeopardBar\logs\agent.log</c>, rotated to <c>agent.log.1</c> at 5 MB.</summary>
public sealed class AgentLog : IDisposable
{
    private const long MaxBytes = 5 * 1024 * 1024;
    private readonly object _gate = new();
    private readonly string _path;
    private StreamWriter? _writer;
    private long _nextRotateTry;
    private bool _disposed;

    public AgentLog()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LeopardBar", "logs");
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "agent.log");
        _writer = Open();
    }

    public string FilePath => _path;

    public void Write(string message)
    {
        string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + message;
        lock (_gate)
        {
            // Callers include timer threads, dedicated threads and power callbacks with no catch of their own, so a log
            // write must never throw: a line that cannot be written (disk full, file locked, disposed) is dropped.
            try
            {
                if (_writer is null)
                {
                    if (_disposed || Environment.TickCount64 < _nextRotateTry)
                    {
                        return;
                    }

                    _writer = Open();
                }

                if (_writer.BaseStream.Length > MaxBytes && Environment.TickCount64 >= _nextRotateTry)
                {
                    _writer.Dispose();
                    _writer = null;
                    try
                    {
                        File.Move(_path, _path + ".1", overwrite: true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Another program holds agent.log.1 (or the log) open. Keep writing to the same file and try again
                        // in a minute.
                        _nextRotateTry = Environment.TickCount64 + 60_000;
                    }

                    _writer = Open();
                }

                _writer.WriteLine(line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                _writer?.Dispose();
                _writer = null;
                _nextRotateTry = Environment.TickCount64 + 60_000;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _writer?.Dispose();
            _writer = null;
        }
    }

    private StreamWriter Open() =>
        new(new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false)) { AutoFlush = true };
}
