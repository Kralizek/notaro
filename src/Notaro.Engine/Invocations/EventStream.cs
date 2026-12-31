using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Notaro.Invocations;

/// <summary>
/// Optional NDJSON stream of Hooksmith event documents. A destination that stops working never changes the outcome of the
/// invocation or blocks it. See docs/design/events.md.
/// </summary>
internal sealed class EventStream : IAsyncDisposable
{
    private static readonly TimeSpan s_opening = TimeSpan.FromSeconds(10), s_drain = TimeSpan.FromSeconds(5);
    private static readonly JsonSerializerOptions s_json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly Channel<byte[]> _pending = Channel.CreateUnbounded<byte[]>();
    private readonly Lock _lock = new();
    private readonly string _invocationId;
    private readonly DiagnosticBag _diagnostics;
    private readonly Stream? _destination;
    private readonly Task _writer;
    private int _sequence;

    private EventStream(Stream? destination, string invocationId, DiagnosticBag diagnostics)
    {
        (_destination, _invocationId, _diagnostics) = (destination, invocationId, diagnostics);
        _writer = destination is null ? Task.CompletedTask : Task.Run(WriteAsync);
    }

    /// <summary>Existing content is kept: the destination may be a pipe, a device or a log of several invocations.</summary>
    public static async Task<EventStream> OpenAsync(string? path, string invocationId, DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        if (path is null)
        {
            return new EventStream(null, invocationId, diagnostics);
        }

        try
        {
            // Opening a named pipe waits for its reader.
            Stream stream = await Task.Run(() =>
            {
                var file = new FileStream(path, new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.Write, Share = FileShare.ReadWrite | FileShare.Delete, BufferSize = 0 });
                if (file.CanSeek)
                {
                    file.Seek(0, SeekOrigin.End);
                }

                return file;
            }, cancellationToken).WaitAsync(s_opening, cancellationToken).ConfigureAwait(false);
            return new EventStream(stream, invocationId, diagnostics);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or TimeoutException)
        {
            throw new NotaroException(DiagnosticCodes.EventsUnavailable, $"The event destination cannot be opened: {e.Message}", e);
        }
    }

    public void Validation(string type, ValidationIdentity validation, JsonObject data) => Emit(type, "validation", validation.Value, data);

    public void Emit(string type, string subjectKind, string subjectId, JsonObject data)
    {
        if (_destination is null)
        {
            return;
        }

        // The sequence number and the position in the stream must agree.
        lock (_lock)
        {
            _pending.Writer.TryWrite([.. JsonSerializer.SerializeToUtf8Bytes(new JsonObject
            {
                ["type"] = type,
                ["timestamp"] = RecordJson.FormatTimestamp(DateTimeOffset.UtcNow),
                ["source"] = new JsonObject { ["kind"] = "notaro", ["id"] = _invocationId },
                ["subject"] = new JsonObject { ["kind"] = subjectKind, ["id"] = subjectId },
                ["metadata"] = new JsonObject { ["version"] = 1, ["invocationId"] = _invocationId, ["sequence"] = ++_sequence },
                ["data"] = data,
            }, s_json), (byte)'\n']);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _pending.Writer.TryComplete();
        try
        {
            await _writer.WaitAsync(s_drain).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
        {
            _diagnostics.Add(DiagnosticCodes.EventsDelivery, DiagnosticSeverity.Warning, $"Some events could not be delivered: {e.Message}");
        }
    }

    private async Task WriteAsync()
    {
        await using Stream destination = _destination!;
        await foreach (byte[] line in _pending.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            await destination.WriteAsync(line).ConfigureAwait(false);
        }
    }
}