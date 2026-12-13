#pragma warning disable FE0415 // Bit-level FNV-1a 64-bit resource key packing is intentional
using System.Net;

namespace Faultline;

/// <summary>
/// Deterministic 64-bit resource keys used by DPOR dependency tracking.
/// Uses FNV-1a 64-bit hashing and monotonic engine-local identifiers instead of
/// randomized <see cref="string.GetHashCode()"/> so conflict detection is identical
/// across processes, operating systems, and .NET versions.
/// </summary>
internal static class SimResourceKeys
{
    private const int TagShift = 56;
    private const ulong PayloadMask = 0x00FF_FFFF_FFFF_FFFFUL;

    private const ulong SyncMemoryTag = 0x01;
    private const ulong SharedRandomTag = 0x02;
    private const ulong HostLifecycleTag = 0x03;
    private const ulong TcpListenerTag = 0x04;
    private const ulong StreamTag = 0x05;
    private const ulong UdpEndpointTag = 0x06;
    private const ulong MulticastTag = 0x07;
    private const ulong FileTag = 0x08;
    private const ulong SemaphoreTag = 0x09;
    private const ulong CustomTag = 0x0A;
    private const ulong TimerSlotTag = 0x0B;
    private const ulong HostRandomTag = 0x0C;
    private const ulong NetworkTopologyTag = 0x0D;
    private const ulong NetworkLinkTag = 0x0E;
    private const ulong HostIsolationTag = 0x0F;
    private const ulong FileSystemTag = 0x10;
    private const ulong TimerInstanceTag = 0x11;

    public static long SyncMemory => Compose(SyncMemoryTag, 1);

    public static long SharedRandom => Compose(SharedRandomTag, 1);

    public static long NetworkTopology => Compose(NetworkTopologyTag, 1);

    public static long ForHostRandom(int hostId)
        => Compose(HostRandomTag, unchecked((ulong)(uint)hostId));

    public static long ForFileSystem(int hostId)
        => Compose(FileSystemTag, unchecked((ulong)(uint)hostId));

    public static long ForHostIsolation(string hostName)
        => Compose(HostIsolationTag, MixString(14695981039346656037UL, hostName));

    public static long ForNetworkLink(string fromHost, string toHost)
    {
        var hash = MixString(14695981039346656037UL, fromHost);
        hash = MixInt(hash, 0x1F);
        hash = MixString(hash, toHost);
        return Compose(NetworkLinkTag, hash);
    }

    public static void RecordNetworkLinkRead(SimEngine engine, string fromHost, string toHost)
    {
        if (!engine.IsTrackingDependencies)
        {
            return;
        }

        engine.RecordResourceAccess(NetworkTopology, isWrite: false);
        engine.RecordResourceAccess(ForHostIsolation(fromHost), isWrite: false);
        engine.RecordResourceAccess(ForHostIsolation(toHost), isWrite: false);
        engine.RecordResourceAccess(ForNetworkLink(fromHost, toHost), isWrite: false);
    }

    public static void RecordNetworkLinkWrite(SimEngine engine, string fromHost, string toHost)
    {
        if (!engine.IsTrackingDependencies)
        {
            return;
        }

        engine.RecordResourceAccess(NetworkTopology, isWrite: false);
        engine.RecordResourceAccess(ForNetworkLink(fromHost, toHost), isWrite: true);
    }

    public static void RecordHostIsolationWrite(SimEngine engine, string hostName)
    {
        if (!engine.IsTrackingDependencies)
        {
            return;
        }

        engine.RecordResourceAccess(NetworkTopology, isWrite: false);
        engine.RecordResourceAccess(ForHostIsolation(hostName), isWrite: true);
    }

    public static void RecordNetworkHeal(SimEngine engine, string hostA, string hostB)
    {
        if (!engine.IsTrackingDependencies)
        {
            return;
        }

        engine.RecordResourceAccess(NetworkTopology, isWrite: false);
        engine.RecordResourceAccess(ForHostIsolation(hostA), isWrite: true);
        engine.RecordResourceAccess(ForHostIsolation(hostB), isWrite: true);
        engine.RecordResourceAccess(ForNetworkLink(hostA, hostB), isWrite: true);
        engine.RecordResourceAccess(ForNetworkLink(hostB, hostA), isWrite: true);
    }

    public static void RecordNetworkTopologyWrite(SimEngine engine)
    {
        if (!engine.IsTrackingDependencies)
        {
            return;
        }

        engine.RecordResourceAccess(NetworkTopology, isWrite: true);
    }

    public static long ForTimerSlot(long fireAtTicks)
        => Compose(TimerSlotTag, unchecked((ulong)fireAtTicks));

    public static long ForTimerInstance(long timerId)
        => Compose(TimerInstanceTag, unchecked((ulong)timerId));

    public static long ForHostLifecycle(int hostId)
        => Compose(HostLifecycleTag, unchecked((ulong)(uint)hostId));

    public static long ForTcpListener(int hostId, int port)
        => Compose(TcpListenerTag, (unchecked((ulong)(uint)hostId) << 24) | unchecked((ulong)(uint)port));

    public static long ForStream(long streamPairId)
        => Compose(StreamTag, unchecked((ulong)streamPairId));

    public static long ForUdpEndpoint(int hostId, int port)
        => Compose(UdpEndpointTag, (unchecked((ulong)(uint)hostId) << 24) | unchecked((ulong)(uint)port));

    public static long ForMulticast(IPAddress multicastAddress)
    {
        var hash = 14695981039346656037UL;
        Span<byte> bytes = stackalloc byte[16];
        if (multicastAddress.TryWriteBytes(bytes, out var written))
        {
            for (var i = 0; i < written; i++)
            {
                hash ^= bytes[i];
                hash *= 1099511628211UL;
            }
        }

        return Compose(MulticastTag, hash);
    }

    public static long ForFile(int hostId, string normalizedPath)
    {
        var hash = MixInt(14695981039346656037UL, hostId);
        hash = MixString(hash, normalizedPath);
        return Compose(FileTag, hash);
    }

    public static long ForSemaphore(long semaphoreId)
        => Compose(SemaphoreTag, unchecked((ulong)semaphoreId));

    public static long ForCustom(string resourceName)
        => Compose(CustomTag, MixString(14695981039346656037UL, resourceName));

    private static long Compose(ulong tag, ulong payload)
        => unchecked((long)((tag << TagShift) | (payload & PayloadMask)));

    private static ulong MixInt(ulong hash, int value)
    {
        var u = unchecked((uint)value);
        for (var i = 0; i < 4; i++)
        {
            hash ^= (byte)(u >> (i * 8));
            hash *= 1099511628211UL;
        }

        return hash;
    }

    private static ulong MixString(ulong hash, string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            hash ^= (byte)(ch & 0xFF);
            hash *= 1099511628211UL;
            hash ^= (byte)(ch >> 8);
            hash *= 1099511628211UL;
        }

        return hash;
    }
}
