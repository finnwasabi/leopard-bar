using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace LeopardBar.Sources.Dsx;

/// <summary>
/// Talks to a running DSX through its <c>DSX_Pipe</c> named pipe, the same channel DSX_Console uses.
/// Request: int32 LE length + UTF-8 JSON array of arguments. Reply: int32 LE length + UTF-8 JSON
/// <c>{ "IsSuccess": bool, "Error": string }</c>, where <c>Error</c> carries the text output.
/// Only read commands are allowed here; profile changes and power off are deliberately not exposed.
/// </summary>
public static class DsxPipeClient
{
    public const string PipeName = "DSX_Pipe";

    private static readonly HashSet<string> ReadOnlyCommands = new(StringComparer.OrdinalIgnoreCase) { "/listDevices", "/listProfiles" };

    /// <summary>Returns the text output, or null when DSX is not running.</summary>
    public static async Task<(bool Success, string Text)?> QueryAsync(string command, int timeoutMs = 2000, CancellationToken ct = default)
    {
        if (!ReadOnlyCommands.Contains(command))
        {
            throw new ArgumentException($"Command '{command}' is not a read-only DSX command.", nameof(command));
        }

        using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(timeoutMs, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }

        // A DSX that accepts the connection and never answers must not stall the source forever: bound the whole exchange.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        byte[] body;
        try
        {
            byte[] request = Encoding.UTF8.GetBytes("[\"" + command + "\"]");
            await pipe.WriteAsync(BitConverter.GetBytes(request.Length), deadline.Token).ConfigureAwait(false);
            await pipe.WriteAsync(request, deadline.Token).ConfigureAwait(false);
            await pipe.FlushAsync(deadline.Token).ConfigureAwait(false);

            byte[] lengthBytes = new byte[4];
            await pipe.ReadExactlyAsync(lengthBytes, deadline.Token).ConfigureAwait(false);
            int length = BitConverter.ToInt32(lengthBytes);
            if (length is <= 0 or > 64 * 1024)
            {
                throw new IOException($"Invalid DSX reply length {length}.");
            }

            body = new byte[length];
            await pipe.ReadExactlyAsync(body, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("DSX did not answer within 2 s.");
        }
        using JsonDocument doc = JsonDocument.Parse(body);
        bool success = doc.RootElement.TryGetProperty("IsSuccess", out JsonElement s) && s.ValueKind == JsonValueKind.True;
        string text = doc.RootElement.TryGetProperty("Error", out JsonElement t) ? t.GetString() ?? string.Empty : string.Empty;
        return (success, text);
    }
}
