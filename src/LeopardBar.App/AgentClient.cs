using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using LeopardBar.Core.Ipc;
using LeopardBar.Core.Settings;

namespace LeopardBar.App;

/// <summary>
/// Pipe client for the agent (<see cref="IpcProtocol"/>). Connects in the background and reconnects every 2 s while the
/// agent is away, subscribes to status events, and matches replies to requests by id. Events and connection changes are
/// raised on a background thread; the UI marshals them.
/// </summary>
public sealed class AgentClient : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<IpcMessage>> _pending = new();
    private readonly SemaphoreSlim _write = new(1, 1);
    private NamedPipeClientStream? _pipe;
    private int _nextId;
    private Task? _loop;

    public event Action<AgentStatus>? StatusReceived;

    public event Action<bool>? ConnectionChanged;

    public bool Connected => _pipe?.IsConnected == true;

    public AgentStatus? LastStatus { get; private set; }

    public void Start() => _loop = Task.Run(RunAsync);

    /// <summary>Starts the agent installed next to this app. Returns false when it is not there.</summary>
    public static bool StartAgent()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "LeopardBar.Agent.exe");
        if (!File.Exists(path))
        {
            return false;
        }

        using Process? _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory });
        return true;
    }

    /// <summary>A read only stream over a frame from <see cref="IpcMessage.Frame"/>, without copying it.</summary>
    public static MemoryStream OpenFrame(ReadOnlyMemory<byte> jpeg) =>
        System.Runtime.InteropServices.MemoryMarshal.TryGetArray(jpeg, out ArraySegment<byte> a) && a.Array is { } array
            ? new MemoryStream(array, a.Offset, a.Count, writable: false)
            : new MemoryStream(jpeg.ToArray(), writable: false);

    public Task<IpcMessage> RequestAsync(string command, AgentSettings? settings = null, bool? paused = null, long? sinceFrame = null, bool? screenOn = null) =>
        SendAsync(new IpcRequest { Command = command, Settings = settings, Paused = paused, SinceFrame = sinceFrame, ScreenOn = screenOn });

    private async Task<IpcMessage> SendAsync(IpcRequest request)
    {
        NamedPipeClientStream pipe = _pipe is { IsConnected: true } p ? p : throw new IOException("The agent is not running.");
        request.Id = Interlocked.Increment(ref _nextId);
        var reply = new TaskCompletionSource<IpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[request.Id] = reply;
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(IpcProtocol.Serialize(request) + "\n");
            await _write.WaitAsync(_stop.Token).ConfigureAwait(false);
            try
            {
                await pipe.WriteAsync(bytes, _stop.Token).ConfigureAwait(false);
                await pipe.FlushAsync(_stop.Token).ConfigureAwait(false);
            }
            finally
            {
                _write.Release();
            }

            IpcMessage message = await reply.Task.WaitAsync(TimeSpan.FromSeconds(5), _stop.Token).ConfigureAwait(false);
            if (message.Status is not null)
            {
                LastStatus = message.Status;
            }

            return message.Ok ? message : throw new InvalidOperationException(message.Error ?? "The agent refused the request.");
        }
        finally
        {
            _pending.TryRemove(request.Id, out _);
        }
    }

    private async Task RunAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            var pipe = new NamedPipeClientStream(".", IpcProtocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.ConnectAsync(1000, _stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                if (!await DelayAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false))
                {
                    return;
                }

                continue;
            }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                return;
            }

            _pipe = pipe;
            Task reader = ReadAsync(pipe);
            ConnectionChanged?.Invoke(true);
            try
            {
                IpcMessage first = await RequestAsync(IpcCommands.Subscribe).ConfigureAwait(false);
                if (first.Status is not null)
                {
                    StatusReceived?.Invoke(first.Status);
                }
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
            {
                // The reader notices a dead pipe; the loop then reconnects.
            }

            await reader.ConfigureAwait(false);
            _pipe = null;
            await pipe.DisposeAsync().ConfigureAwait(false);
            foreach (TaskCompletionSource<IpcMessage> waiting in _pending.Values)
            {
                waiting.TrySetException(new IOException("The agent closed the connection."));
            }

            ConnectionChanged?.Invoke(false);
            if (!await DelayAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    private async Task ReadAsync(NamedPipeClientStream pipe)
    {
        try
        {
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 256 * 1024, leaveOpen: true);
            while (!_stop.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false);
                if (line is null)
                {
                    return;
                }

                IpcMessage? message;
                try
                {
                    message = IpcProtocol.ParseMessage(line);
                }
                catch (System.Text.Json.JsonException)
                {
                    continue;
                }

                if (message is null)
                {
                    continue;
                }

                if (message.Event is not null)
                {
                    if (message.Status is not null)
                    {
                        LastStatus = message.Status;
                        StatusReceived?.Invoke(message.Status);
                    }
                }
                else if (_pending.TryGetValue(message.Id, out TaskCompletionSource<IpcMessage>? waiting))
                {
                    waiting.TrySetResult(message);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // Agent gone or app closing.
        }
    }

    private async Task<bool> DelayAsync(TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay, _stop.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _pipe?.Dispose();
        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(1));
        }
        catch (AggregateException)
        {
            // Cancelled.
        }

        _stop.Dispose();
        _write.Dispose();
    }
}
