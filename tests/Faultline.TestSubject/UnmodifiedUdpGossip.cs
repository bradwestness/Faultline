using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Faultline.TestSubject;

/// <summary>
/// Zero-Faultline-dependency <see cref="UdpClient"/> unicast and multicast gossip helper
/// used to verify transparent IL rewriting over <c>SimUdpSocket</c>.
/// </summary>
public static class UnmodifiedUdpGossip
{
    public static async Task<List<string>> ReceiveManyAsync(int port, int expectedCount, CancellationToken cancellationToken)
    {
        using var receiver = new UdpClient(port);
        var results = new List<string>(expectedCount);
        while (results.Count < expectedCount)
        {
            var result = await receiver.ReceiveAsync(cancellationToken);
            results.Add(Encoding.UTF8.GetString(result.Buffer));
        }

        return results;
    }

    public static async Task<int> SendUnicastAsync(string targetHost, int targetPort, string message, CancellationToken cancellationToken)
    {
        using var sender = new UdpClient();
        var bytes = Encoding.UTF8.GetBytes(message);
        return await sender.SendAsync(bytes, targetHost, targetPort, cancellationToken);
    }

    public static async Task<int> SendConnectedAsync(string targetHost, int targetPort, string message, CancellationToken cancellationToken)
    {
        using var sender = new UdpClient(targetHost, targetPort);
        var bytes = Encoding.UTF8.GetBytes(message);
        return await sender.SendAsync(bytes, cancellationToken);
    }

    public static async Task<List<string>> JoinAndReceiveMulticastAsync(
        IPAddress multicastGroup,
        int port,
        int expectedCount,
        bool loopback,
        CancellationToken cancellationToken)
    {
        using var client = new UdpClient(new IPEndPoint(IPAddress.Any, port));
        client.MulticastLoopback = loopback;
        client.JoinMulticastGroup(multicastGroup);

        var received = new List<string>(expectedCount);
        try
        {
            while (received.Count < expectedCount)
            {
                var packet = await client.ReceiveAsync(cancellationToken);
                received.Add(Encoding.UTF8.GetString(packet.Buffer));
            }
        }
        finally
        {
            client.DropMulticastGroup(multicastGroup);
        }

        return received;
    }

    public static async Task BroadcastMulticastAsync(IPAddress multicastGroup, int port, string message, CancellationToken cancellationToken)
    {
        using var sender = new UdpClient(AddressFamily.InterNetwork);
        var bytes = Encoding.UTF8.GetBytes(message);
        await sender.SendAsync(bytes, new IPEndPoint(multicastGroup, port), cancellationToken);
    }
}
