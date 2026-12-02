using System.Text;

namespace Faultline;

public readonly record struct SimTraceEntry(
    long Step,
    DateTimeOffset SimTime,
    string? HostName,
    string Category,
    string Detail);

/// <summary>
/// Records a bounded deterministic timeline of simulation events for post-mortem failure diagnostics.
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
}
