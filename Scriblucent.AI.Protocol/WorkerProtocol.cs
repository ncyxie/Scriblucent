using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scriblucent.AI.Protocol;

// ── Host → Worker requests ──────────────────────────────────────────────

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(WorkerStartRequest), "start")]
[JsonDerivedType(typeof(WorkerGenerateRequest), "generate")]
[JsonDerivedType(typeof(WorkerCancelRequest), "cancel")]
public abstract record WorkerRequest;

/// <summary>Loads the model; answered by <see cref="WorkerStartedResponse"/> or an error.</summary>
public sealed record WorkerStartRequest : WorkerRequest
{
    public string ModelPath { get; init; } = "";
    public int ContextSize { get; init; }

    /// <summary>The graphics card to use, as <see cref="CardNames"/> has it.</summary>
    public string Card { get; init; } = "";
}

/// <summary>One prompt. A request that arrives while another is being answered is answered at once, between
/// two words of the first, which then goes on as if nothing had happened.</summary>
public sealed record WorkerGenerateRequest : WorkerRequest
{
    public string RequestId { get; init; } = "";

    /// <summary>With the model's own marks around it: the worker sends it as it is.</summary>
    public string Prompt { get; init; } = "";
    public IReadOnlyList<string> Stops { get; init; } = [];

    /// <summary>GBNF; its first rule is "root".</summary>
    public string Grammar { get; init; } = "";
    public uint Seed { get; init; }
    public int MaxTokens { get; init; }
    public float Temperature { get; init; }
    public float TopP { get; init; }
    public int TopK { get; init; }

    /// <summary>The answers are single letters, and the model's belief in each of A to F is wanted.</summary>
    public bool Letters { get; init; }
}

/// <summary>Stops one answer; the model stays loaded.</summary>
public sealed record WorkerCancelRequest : WorkerRequest
{
    public string RequestId { get; init; } = "";
}

// ── Worker → Host responses ─────────────────────────────────────────────

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(WorkerStartedResponse), "started")]
[JsonDerivedType(typeof(WorkerTokenResponse), "token")]
[JsonDerivedType(typeof(WorkerGenerateCompleteResponse), "complete")]
[JsonDerivedType(typeof(WorkerErrorResponse), "error")]
public abstract record WorkerResponse
{
    /// <summary>Which request it answers; empty for the start request.</summary>
    public string RequestId { get; init; } = "";
}

public sealed record WorkerStartedResponse : WorkerResponse
{
    /// <summary>The graphics card it runs on: another than was asked for when that one was not found; "" for the processor.</summary>
    public string Card { get; init; } = "";
}

public sealed record WorkerTokenResponse : WorkerResponse
{
    public string Text { get; init; } = "";
}

public sealed record WorkerGenerateCompleteResponse : WorkerResponse
{
    /// <summary>The limit was reached before the model was done.</summary>
    public bool Cut { get; init; }

    /// <summary>Answer by answer, the belief in A, B, C...</summary>
    public IReadOnlyList<float[]> Picks { get; init; } = [];
}

public sealed record WorkerErrorResponse : WorkerResponse
{
    public string Message { get; init; } = "";

    /// <summary>The prompt does not fit the model: nothing is wrong with the machine.</summary>
    public bool TooLong { get; init; }
}

// ── Wire protocol helpers ───────────────────────────────────────────────

public static class WorkerWire
{
    private static readonly JsonSerializerOptions s_options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public static string SerializeResponse(WorkerResponse response)
        => JsonSerializer.Serialize(response, s_options);

    public static string SerializeRequest(WorkerRequest request)
        => JsonSerializer.Serialize(request, s_options);

    public static WorkerRequest? DeserializeRequest(string json)
        => JsonSerializer.Deserialize<WorkerRequest>(json, s_options);

    public static WorkerResponse? DeserializeResponse(string json)
        => JsonSerializer.Deserialize<WorkerResponse>(json, s_options);

    public static async Task WriteResponseAsync(Stream stream, WorkerResponse response, CancellationToken ct = default)
    {
        var json = SerializeResponse(response) + "\n";
        var bytes = Encoding.UTF8.GetBytes(json);
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);
    }

    public static async Task WriteRequestAsync(Stream stream, WorkerRequest request, CancellationToken ct = default)
    {
        var json = SerializeRequest(request) + "\n";
        var bytes = Encoding.UTF8.GetBytes(json);
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);
    }
}

/// <summary>
/// Stateful newline-delimited-JSON reader for one pipe connection. Named pipes opened in
/// PipeTransmissionMode.Byte give no message-boundary guarantee - a single ReadAsync can
/// legitimately return two or more already-written messages concatenated together (this happens
/// routinely during token streaming, where the worker can write faster than the host reads).
/// A stateless "read once, take the first line, discard the rest" reader silently drops any
/// message that arrives coalesced with another - this class instead buffers unconsumed bytes
/// across calls so nothing is ever lost. Scanning for the newline at the byte level (rather than
/// decoding each raw read chunk independently) also avoids corrupting a multi-byte UTF-8
/// character that happens to straddle two reads, since '\n' (0x0A) can never appear as part of a
/// multi-byte UTF-8 sequence.
/// </summary>
public sealed class WorkerLineReader
{
    private readonly Stream _stream;
    private byte[] _buffer = new byte[4096];
    private int _length;

    public WorkerLineReader(Stream stream)
    {
        _stream = stream;
    }

    public async Task<WorkerRequest?> ReadRequestAsync(CancellationToken ct = default)
    {
        var line = await ReadLineAsync(ct);
        return line is null ? null : WorkerWire.DeserializeRequest(line);
    }

    public async Task<WorkerResponse?> ReadResponseAsync(CancellationToken ct = default)
    {
        var line = await ReadLineAsync(ct);
        return line is null ? null : WorkerWire.DeserializeResponse(line);
    }

    private async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        while (true)
        {
            var newlineIndex = Array.IndexOf(_buffer, (byte)'\n', 0, _length);
            if (newlineIndex >= 0)
            {
                var line = Encoding.UTF8.GetString(_buffer, 0, newlineIndex).Trim();

                var remaining = _length - (newlineIndex + 1);
                Buffer.BlockCopy(_buffer, newlineIndex + 1, _buffer, 0, remaining);
                _length = remaining;

                if (line.Length > 0)
                    return line;

                continue; // blank line - keep looking, matches the previous reader's behavior
            }

            if (_length == _buffer.Length)
                Array.Resize(ref _buffer, _buffer.Length * 2);

            var bytesRead = await _stream.ReadAsync(_buffer.AsMemory(_length, _buffer.Length - _length), ct);
            if (bytesRead == 0)
                return null;

            _length += bytesRead;
        }
    }
}
