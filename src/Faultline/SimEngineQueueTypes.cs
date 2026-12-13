namespace Faultline;

internal readonly record struct SimReadyItem(
    SimHost? Host,
    int HostGeneration,
    int LaneId,
    Action Callback,
    SimSynchronizationContext? SyncContext = null);

internal readonly record struct SimTimedEvent(
    SimHost? Host,
    int HostGeneration,
    int LaneId,
    Action Callback,
    SimEventHandle Handle,
    SimSynchronizationContext? SyncContext = null);

internal readonly record struct SimEventKey(long TimestampTicks, long SequenceId) : IComparable<SimEventKey>
{
    public int CompareTo(SimEventKey other)
    {
        var cmp = TimestampTicks.CompareTo(other.TimestampTicks);
        return cmp != 0 ? cmp : SequenceId.CompareTo(other.SequenceId);
    }
}

internal readonly record struct SimScheduleCandidate(int LaneId, int HostId);

internal readonly record struct SimResourceAccess(long Key, bool IsWrite);
