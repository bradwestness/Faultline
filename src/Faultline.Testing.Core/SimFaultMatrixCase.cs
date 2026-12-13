namespace Faultline.Testing;

/// <summary>
/// A single named fault-injection cell inside a multi-host fault matrix.
/// </summary>
public sealed class SimFaultMatrixCase
{
    public SimFaultMatrixCase(string name, SimFaultCategories category, SimFaultSchedule schedule)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(schedule);

        Name = name.Trim();
        Category = category;
        Schedule = schedule;
    }

    public string Name { get; }

    public SimFaultCategories Category { get; }

    public SimFaultSchedule Schedule { get; }

    public override string ToString() => $"{Name} ({Category}, {Schedule.Count} action(s))";
}
