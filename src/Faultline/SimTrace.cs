using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Faultline;

public readonly record struct SimTraceEntry(
    long Step,
    DateTimeOffset SimTime,
    string? HostName,
    string Category,
    string Detail);

public sealed record ChromeTraceEvent(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("cat")] string Category,
    [property: JsonPropertyName("ph")] string Phase,
    [property: JsonPropertyName("ts")] long TimestampMicroseconds,
    [property: JsonPropertyName("pid")] int ProcessId,
    [property: JsonPropertyName("tid")] int ThreadId,
    [property: JsonPropertyName("args")] ChromeTraceArgs Args);

public sealed record ChromeTraceArgs(
    [property: JsonPropertyName("step")] long Step,
    [property: JsonPropertyName("host")] string Host);

public sealed record ChromeTraceDocument(
    [property: JsonPropertyName("traceEvents")] ImmutableArray<ChromeTraceEvent> TraceEvents);

[ExcludeFromCodeCoverage]
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Serialization)]
[JsonSerializable(typeof(ImmutableArray<SimTraceEntry>))]
[JsonSerializable(typeof(ChromeTraceDocument))]
internal sealed partial class SimTraceJsonContext : JsonSerializerContext;

/// <summary>
/// Records a bounded deterministic timeline of simulation events for post-mortem failure diagnostics
/// and structured JSON / Chrome Trace (Perfetto) export.
/// </summary>
public sealed class SimTrace
{
    private readonly int _capacity;
    private readonly Queue<SimTraceEntry> _entries;

    public SimTrace(int capacity = 512)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
        _entries = new Queue<SimTraceEntry>(Math.Min(capacity, 64));
    }

    public int Count => _entries.Count;

    public IReadOnlyCollection<SimTraceEntry> Entries => _entries;

    public void Record(long step, DateTimeOffset simTime, string? hostName, string category, string detail)
    {
        if (_entries.Count >= _capacity)
        {
            _entries.Dequeue();
        }

        _entries.Enqueue(new SimTraceEntry(step, simTime, hostName, category, detail));
    }

    public string FormatTail(int maxEntries = 25)
    {
        if (_entries.Count == 0)
        {
            return "(no trace events recorded)";
        }

        var skip = Math.Max(0, _entries.Count - maxEntries);
        var sb = new StringBuilder();
        var i = 0;
        foreach (var entry in _entries)
        {
            if (i++ < skip)
            {
                continue;
            }

            sb.Append('[')
              .Append(entry.Step)
              .Append("] ")
              .Append(entry.SimTime.ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture))
              .Append(' ')
              .Append(entry.HostName ?? "world")
              .Append(" | ")
              .Append(entry.Category)
              .Append(": ")
              .AppendLine(entry.Detail);
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Exports all recorded trace entries as a JSON array.
    /// </summary>
    public string ToJson()
    {
        ImmutableArray<SimTraceEntry> snapshot = [.. _entries];
        return JsonSerializer.Serialize(snapshot, SimTraceJsonContext.Default.ImmutableArraySimTraceEntry);
    }

    /// <summary>
    /// Exports recorded trace entries in Chrome Trace Event Format (<c>chrome://tracing</c> and Perfetto).
    /// </summary>
    public string ToChromeTraceJson()
    {
        var hostIds = new Dictionary<string, int>(StringComparer.Ordinal);
        var events = new List<ChromeTraceEvent>(_entries.Count);
        var baseTicks = _entries.Count > 0 ? _entries.Peek().SimTime.UtcTicks : 0L;

        foreach (var entry in _entries)
        {
            var host = entry.HostName ?? "world";
            if (!hostIds.TryGetValue(host, out var tid))
            {
                tid = hostIds.Count + 1;
                hostIds[host] = tid;
            }

            var tsMicros = (entry.SimTime.UtcTicks - baseTicks) / (TimeSpan.TicksPerMillisecond / 1000);
            events.Add(new ChromeTraceEvent(
                Name: $"{entry.Category}: {entry.Detail}",
                Category: entry.Category,
                Phase: "i",
                TimestampMicroseconds: tsMicros,
                ProcessId: 1,
                ThreadId: tid,
                Args: new ChromeTraceArgs(entry.Step, host)));
        }

        var doc = new ChromeTraceDocument([.. events]);
        return JsonSerializer.Serialize(doc, SimTraceJsonContext.Default.ChromeTraceDocument);
    }
}
