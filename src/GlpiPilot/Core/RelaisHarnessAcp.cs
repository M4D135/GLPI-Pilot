using System.Collections.Concurrent;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace GlpiPilot.Core;

/// <summary>Lines of a pipe shared with another process, each one bounded: a longer one ends the exchange.</summary>
internal sealed class RelaisLineReader(Stream stream, int maximum)
{
    private readonly byte[] buffer = new byte[16384];
    private int start, end;

    /// <summary>The next line without its end, or null at the end of the stream. What follows the last line end is no line.</summary>
    internal async Task<byte[]?> ReadAsync(CancellationToken ct)
    {
        using var line = new MemoryStream();
        while (true)
        {
            int found = Array.IndexOf(buffer, (byte)'\n', start, end - start);
            int upTo = found < 0 ? end : found;
            if (line.Length + upTo - start > maximum) throw new InvalidDataException("Ligne trop longue.");
            line.Write(buffer, start, upTo - start);
            if (found >= 0)
            {
                start = found + 1;
                var bytes = line.ToArray();
                return bytes is [.., (byte)'\r'] ? bytes[..^1] : bytes;
            }
            start = end = 0;
            end = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (end == 0) return null;
        }
    }
}

/// <summary>An error the other side answered: its code and the name it gives. Its message may quote the question: it is not kept.</summary>
internal sealed class RelaisAcpException(int code, string name) : IOException("Le composant a refusé une demande (" + code + (name.Length > 0 ? ", " + name : "") + ").")
{
    internal int Code { get; } = code;
    internal string Name { get; } = name;
}

/// <summary>The Agent Client Protocol over the two pipes of a child: JSON-RPC, one message per line. Every permission the agent asks
/// for is refused, and every other request too: this client offers it neither files nor a terminal.</summary>
internal sealed class RelaisAcpClient : IDisposable
{
    internal const int MaximumLine = 4 * 1024 * 1024, MaximumNoise = 200;
    internal static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly Stream output;
    private readonly Action<string, JsonElement> notified;
    private readonly SemaphoreSlim writing = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> waiting = new();
    private readonly CancellationTokenSource stopped = new();
    private long last;
    private int refused;

    /// <summary>The method and the parameters of each notification are given in the order of the pipe, before the answer that follows
    /// them.</summary>
    internal RelaisAcpClient(Stream input, Stream output, Action<string, JsonElement> notified)
    {
        this.output = output;
        this.notified = notified;
        Closed = ReadAsync(input);
    }

    /// <summary>Completes when the other side closed its pipe or stopped speaking the protocol. Never fails.</summary>
    internal Task Closed { get; }
    /// <summary>Requests of the agent that were refused: permissions, files, terminals.</summary>
    internal int Refused => Volatile.Read(ref refused);

    internal async Task<JsonElement> RequestAsync(string method, object parameters, CancellationToken ct)
    {
        long id = Interlocked.Increment(ref last);
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        waiting[id] = answer;
        try
        {
            // The end of the pipe fails every request it finds waiting: one that comes later sees it here.
            if (stopped.IsCancellationRequested) throw Ended();
            await WriteAsync(new { jsonrpc = "2.0", id, method, @params = parameters }, ct).ConfigureAwait(false);
            return await answer.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally { waiting.TryRemove(id, out _); }
    }

    internal Task NotifyAsync(string method, object parameters, CancellationToken ct) => WriteAsync(new { jsonrpc = "2.0", method, @params = parameters }, ct);

    private static IOException Ended() => new("Le composant s’est arrêté.");

    private async Task WriteAsync(object message, CancellationToken ct)
    {
        var line = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        await writing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await output.WriteAsync(line, ct).ConfigureAwait(false);
            await output.WriteAsync("\n"u8.ToArray(), ct).ConfigureAwait(false);
            await output.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException) { throw Ended(); }
        finally { writing.Release(); }
    }

    private async Task ReadAsync(Stream input)
    {
        await Task.Yield();
        var lines = new RelaisLineReader(input, MaximumLine);
        int noise = 0;
        try
        {
            while (await lines.ReadAsync(stopped.Token).ConfigureAwait(false) is { } line)
                if (line.Length > 0 && !await TakeAsync(line).ConfigureAwait(false) && ++noise > MaximumNoise) break;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ObjectDisposedException or OperationCanceledException) { }
        finally
        {
            stopped.Cancel();
            foreach (var answer in waiting.Values) answer.TrySetException(Ended());
        }
    }

    // False for a line that is no message of the protocol: a diagnostic printed by mistake is skipped.
    private async Task<bool> TakeAsync(byte[] line)
    {
        JsonElement message;
        try { using var document = JsonDocument.Parse(line); message = document.RootElement.Clone(); }
        catch (JsonException) { return false; }
        if (message.ValueKind != JsonValueKind.Object) return false;
        bool named = message.TryGetProperty("method", out var method) && method.ValueKind == JsonValueKind.String;
        bool numbered = message.TryGetProperty("id", out var id) && id.ValueKind is JsonValueKind.Number or JsonValueKind.String;
        var parameters = message.TryGetProperty("params", out var given) ? given : default;
        if (named && numbered)
        {
            Interlocked.Increment(ref refused);
            await RefuseAsync(id, method.GetString()!, parameters).ConfigureAwait(false);
            return true;
        }
        if (named) { notified(method.GetString()!, parameters); return true; }
        if (!numbered || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var number) || !waiting.TryGetValue(number, out var answer)) return false;
        if (message.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            int code = error.TryGetProperty("code", out var value) && value.TryGetInt32(out var parsed) ? parsed : 0;
            var name = error.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object ? Text(data, "errorName") : "";
            answer.TrySetException(new RelaisAcpException(code, name.Length > 60 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') ? "" : name));
        }
        else answer.TrySetResult(message.TryGetProperty("result", out var result) ? result : default);
        return true;
    }

    private async Task RefuseAsync(JsonElement id, string method, JsonElement parameters)
    {
        object outcome = Rejection(parameters) is { } option ? new { outcome = "selected", optionId = option } : new { outcome = "cancelled" };
        object answer = method == "session/request_permission" ? new { jsonrpc = "2.0", id, result = new { outcome } }
            : new { jsonrpc = "2.0", id, error = new { code = -32601, message = "Method not found" } };
        try { await WriteAsync(answer, stopped.Token).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or OperationCanceledException) { }
    }

    // The option that refuses once. Without one nothing is chosen, and nothing is granted either.
    private static string? Rejection(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("options", out var options) || options.ValueKind != JsonValueKind.Array) return null;
        string? Option(string kind) => options.EnumerateArray().Where(o => o.ValueKind == JsonValueKind.Object && Text(o, "kind") == kind && Text(o, "optionId").Length > 0)
            .Select(o => Text(o, "optionId")).FirstOrDefault();
        return Option("reject_once") ?? Option("reject_always");
    }

    /// <summary>A text property of an object, empty when it is something else.</summary>
    internal static string Text(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString()! : "";

    public void Dispose() => stopped.Cancel();
}
