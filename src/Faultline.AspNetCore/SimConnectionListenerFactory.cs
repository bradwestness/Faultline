using System.Net;
using Microsoft.AspNetCore.Connections;

namespace Faultline.AspNetCore;

/// <summary>
/// Kestrel <see cref="IConnectionListenerFactory"/> that binds endpoints onto a Faultline
/// <see cref="SimHost"/>'s virtual network instead of real OS sockets.
/// </summary>
public sealed class SimConnectionListenerFactory(SimHost host) : IConnectionListenerFactory
{
    private readonly SimHost _host = host ?? throw new ArgumentNullException(nameof(host));

    public ValueTask<IConnectionListener> BindAsync(EndPoint endpoint, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);

        var port = endpoint switch
        {
            IPEndPoint ip => ip.Port,
            DnsEndPoint dns => dns.Port,
            _ => throw new NotSupportedException($"Unsupported endpoint type '{endpoint.GetType().Name}'."),
        };

        var listener = _host.Listen(port);
        return ValueTask.FromResult<IConnectionListener>(new SimConnectionListener(endpoint, listener));
    }
}
