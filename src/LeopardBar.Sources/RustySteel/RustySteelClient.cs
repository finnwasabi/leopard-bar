using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using LeopardBar.Core.Audio;

namespace LeopardBar.Sources.RustySteel;

/// <summary>
/// Asks a running RustySteel for its active output over the named pipe <c>RustySteelGG-s{session}</c>: one JSON object
/// per line. One connection is kept open between polls and dropped on any error; a new one is tried at most every
/// few seconds. Only <c>status</c> is ever sent: <c>mixer</c> would take the meter peaks away from RustySteel's own window
/// and <c>hello</c> would register this process as a part of RustySteel. Not thread safe: one read at a time.
/// </summary>
public sealed class RustySteelClient : IDisposable
{
    private const int MaxLine = 1 << 20;
    private const int ConnectTimeoutMs = 100;

    private readonly string _pipeName;
    private readonly TimeSpan _retryDelay;
    private readonly TimeSpan _replyTimeout;
    private NamedPipeClientStream? _pipe;
    private byte[] _buffer = new byte[4096];
    private long _retryAt;

    /// <param name="pipeName">Pipe to use instead of RustySteel's own (tests).</param>
    /// <param name="retryDelay">Wait after a failure, 3 s by default.</param>
    /// <param name="replyTimeout">Longest wait for an answer, 1 s by default.</param>
    public RustySteelClient(string? pipeName = null, TimeSpan? retryDelay = null, TimeSpan? replyTimeout = null)
    {
        _pipeName = pipeName ?? DefaultPipeName();
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(3);
        _replyTimeout = replyTimeout ?? TimeSpan.FromSeconds(1);
    }

    /// <summary>Why the last read gave no device, for the source status line; empty after a good read.</summary>
    public string Detail { get; private set; } = string.Empty;

    public static string DefaultPipeName()
    {
        using Process self = Process.GetCurrentProcess();
        return $"RustySteelGG-s{self.SessionId}";
    }

    /// <summary>The endpoint id RustySteel plays media on, or null when it is not running, does not answer or plays nothing.</summary>
    public async Task<string?> ReadOutputAsync(CancellationToken ct = default)
    {
        if (_pipe is null && Environment.TickCount64 < _retryAt)
        {
            return null;
        }

        // A kept connection may have died since the last poll because RustySteel restarted: then try a new one right away.
        bool kept = _pipe is not null;
        try
        {
            try
            {
                return await AskAsync(ct).ConfigureAwait(false);
            }
            catch (IOException) when (kept)
            {
                Drop();
                return await AskAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Drop();
            throw;
        }
        catch (TimeoutException)
        {
            // Only connecting throws this: the pipe does not exist, or every instance is busy.
            Fail("RustySteel is not running");
        }
        catch (OperationCanceledException)
        {
            Fail("RustySteel does not answer");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ObjectDisposedException or InvalidOperationException)
        {
            Fail("RustySteel: " + ex.Message);
        }

        return null;
    }

    public void Dispose() => Drop();

    private async Task<string?> AskAsync(CancellationToken ct)
    {
        NamedPipeClientStream? pipe = _pipe;
        if (pipe is null)
        {
            pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            _pipe = pipe;
            await pipe.ConnectAsync(ConnectTimeoutMs, ct).ConfigureAwait(false);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(_replyTimeout);
        await pipe.WriteAsync("{\"type\":\"status\"}\n"u8.ToArray(), deadline.Token).ConfigureAwait(false);

        int length = 0;
        while (length == 0 || _buffer[length - 1] != (byte)'\n')
        {
            if (length == _buffer.Length)
            {
                if (length >= MaxLine)
                {
                    throw new IOException("answer too long");
                }

                Array.Resize(ref _buffer, length * 2);
            }

            int read = await pipe.ReadAsync(_buffer.AsMemory(length), deadline.Token).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException("connection closed");
            }

            length += read;
        }

        string? id = RustySteelParser.ActiveOutput(_buffer.AsMemory(0, length));
        Detail = id is null ? "the sound of RustySteel is off" : string.Empty;
        return id;
    }

    private void Fail(string detail)
    {
        Drop();
        Detail = detail;
        _retryAt = Environment.TickCount64 + (long)_retryDelay.TotalMilliseconds;
    }

    private void Drop()
    {
        _pipe?.Dispose();
        _pipe = null;
    }
}
