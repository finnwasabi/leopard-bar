using System.Buffers;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using LeopardBar.Core.Ipc;

namespace LeopardBar.Agent;

/// <summary>
/// Named pipe server for the window app (<see cref="IpcProtocol"/>). Only the current user can connect
/// (<see cref="PipeOptions.CurrentUserOnly"/>). Each connection reads one request per line and answers in order; a
/// subscribed connection also receives status events from <see cref="Broadcast"/>. A broken client only ends its own
/// connection.
/// </summary>
internal sealed class IpcServer : IDisposable
{
    private const int MaxClients = 4;
    private readonly Action<string> _log;
    private readonly Func<IpcRequest, IpcMessage> _handle;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private readonly List<Connection> _connections = [];
    private Task? _accept;

    public IpcServer(Action<string> log, Func<IpcRequest, IpcMessage> handle)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _handle = handle ?? throw new ArgumentNullException(nameof(handle));
    }

    /// <summary>True while at least one connection wants status events.</summary>
    public bool HasSubscribers
    {
        get
        {
            lock (_gate)
            {
                return _connections.Any(c => c.Subscribed);
            }
        }
    }

    public void Start() => _accept = Task.Run(AcceptLoopAsync);

    /// <summary>Sends an event to every subscribed connection. Never blocks the caller on a slow client.</summary>
    public void Broadcast(IpcMessage message)
    {
        Connection[] targets;
        lock (_gate)
        {
            targets = [.. _connections.Where(c => c.Subscribed)];
        }

        if (targets.Length == 0)
        {
            return;
        }

        foreach (Connection c in targets)
        {
            _ = c.SendAsync(message);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        lock (_gate)
        {
            foreach (Connection c in _connections)
            {
                c.Dispose();
            }

            _connections.Clear();
        }

        try
        {
            _accept?.Wait(TimeSpan.FromSeconds(1));
        }
        catch (AggregateException)
        {
            // Cancelled.
        }

        _stop.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(IpcProtocol.PipeName, PipeDirection.InOut, MaxClients, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                var connection = new Connection(pipe);
                pipe = null;
                lock (_gate)
                {
                    _connections.Add(connection);
                }

                _ = Task.Run(() => ServeAsync(connection));
            }
            catch (OperationCanceledException)
            {
                pipe?.Dispose();
                return;
            }
            catch (IOException ex)
            {
                // All instances busy (MaxClients) or the pipe name is taken: wait and try again.
                pipe?.Dispose();
                _log($"ipc: accept failed: {ex.Message}");
                try
                {
                    await Task.Delay(1000, _stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    private async Task ServeAsync(Connection connection)
    {
        try
        {
            using var reader = new StreamReader(connection.Pipe, new UTF8Encoding(false), false, 64 * 1024, leaveOpen: true);
            var lines = new BoundedLineReader(reader, IpcProtocol.MaxLineChars);
            while (!_stop.IsCancellationRequested)
            {
                // A line over the limit throws IOException, which ends this connection below.
                string? line = await lines.ReadLineAsync(_stop.Token).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (line.Length == 0)
                {
                    continue;
                }

                IpcMessage reply;
                IpcRequest? request = null;
                try
                {
                    request = line.Length > IpcProtocol.MaxLineChars ? null : IpcProtocol.ParseRequest(line);
                    reply = request is null
                        ? new IpcMessage { Ok = false, Error = "Malformed request." }
                        : _handle(request);
                }
                catch (System.Text.Json.JsonException ex)
                {
                    reply = new IpcMessage { Ok = false, Error = "Malformed request: " + ex.Message };
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
                {
                    reply = new IpcMessage { Id = request?.Id ?? 0, Ok = false, Error = ex.Message };
                }

                if (request?.Command == IpcCommands.Subscribe && reply.Ok)
                {
                    connection.Subscribed = true;
                }

                try
                {
                    await connection.SendAsync(reply).ConfigureAwait(false);
                }
                finally
                {
                    reply.AfterSend?.Invoke();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // Client went away or the agent is stopping.
        }
        finally
        {
            lock (_gate)
            {
                _connections.Remove(connection);
            }

            connection.Dispose();
        }
    }

    private sealed class Connection(NamedPipeServerStream pipe) : IDisposable
    {
        private readonly SemaphoreSlim _write = new(1, 1);

        // Reused for every message on this connection, under _write: a frame reply is several hundred KB, and building
        // it as strings left that much large object garbage per frame.
        private readonly ArrayBufferWriter<byte> _buffer = new(4 * 1024);
        private Utf8JsonWriter? _json;
        private int _disposed;

        public NamedPipeServerStream Pipe { get; } = pipe;

        public volatile bool Subscribed;

        public async Task SendAsync(IpcMessage message)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            try
            {
                await _write.WaitAsync().ConfigureAwait(false);
                try
                {
                    _buffer.ResetWrittenCount();
                    if (_json is null)
                    {
                        _json = new Utf8JsonWriter(_buffer);
                    }
                    else
                    {
                        _json.Reset(_buffer);
                    }

                    IpcProtocol.Serialize(_json, message);
                    _json.Flush();
                    _buffer.GetSpan(1)[0] = (byte)'\n';
                    _buffer.Advance(1);

                    // A client that stops reading must not stall the agent: give up after 2 s and drop the connection.
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await Pipe.WriteAsync(_buffer.WrittenMemory, timeout.Token).ConfigureAwait(false);
                    await Pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
                }
                finally
                {
                    _write.Release();
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                Dispose();
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            Pipe.Dispose();
        }
    }
}
