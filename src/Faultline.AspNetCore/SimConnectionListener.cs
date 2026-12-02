using System.Net;
using Faultline.Network;
using Microsoft.AspNetCore.Connections;

namespace Faultline.AspNetCore;

/// <summary>
/// Kestrel <see cref="IConnectionListener"/> accepting incoming <see cref="SimStream"/> connections
/// from a Faultline <see cref="SimListener"/>.
/// </summary>
public sealed class SimConnectionListener : IConnectionListener
{
    private readonly SimListener _listener;
    private long _nextConnectionId;

    internal SimConnectionListener(EndPoint endPoint, SimListener listener)
    {
        EndPoint = endPoint;
        _listener = listener;
    }

    public EndPoint EndPoint { get; }

    public async ValueTask<ConnectionContext?> AcceptAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var stream = await _listener.AcceptAsync(cancellationToken);
            var id = $"{_listener.HostName}:{_listener.Port}-{++_nextConnectionId}";
            return new SimConnectionContext(id, stream);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    public ValueTask UnbindAsync(CancellationToken cancellationToken = default)
    {
        _listener.Dispose();
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _listener.Dispose();
        return ValueTask.CompletedTask;
    }
}
