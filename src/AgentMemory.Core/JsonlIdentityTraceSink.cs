using System.Text.Json;
using System.Text.Json.Serialization;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Services;

namespace AgentMemory.Core;

/// <summary>
/// TRACE-2a: appends each identity trace record as one JSON line. Thread-safe; append-only; flushed on dispose (and each
/// record is written whole under a lock, so concurrent writers never interleave a line). Holds ids and codes only, as the record does.
/// </summary>
public sealed class JsonlIdentityTraceSink : IIdentityTraceSink, IDisposable
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly object _gate = new();
    private readonly StreamWriter _writer;
    private bool _disposed;

    /// <summary>Opens <paramref name="path"/> for append (created, with its folder, when missing).</summary>
    public JsonlIdentityTraceSink(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
        _writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new System.Text.UTF8Encoding(false));
    }

    /// <inheritdoc />
    public void Record(IdentityTraceRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var line = JsonSerializer.Serialize(record, Json);
        lock (_gate)
        {
            if (_disposed) return;
            _writer.WriteLine(line);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _writer.Flush();
            _writer.Dispose();
        }
    }
}
