using System.Globalization;
using System.Text;
using Faultline;
using Faultline.Network;

namespace Faultline.Samples.LeaderElection;

public enum ElectionRole
{
    Follower,
    Candidate,
    Leader,
}

/// <summary>
/// A Raft-style leader election node communicating over <see cref="SimNetwork"/> and persisting
/// its voted term to <see cref="SimHost.FileSystem"/> so restarts never double-vote in the same term.
/// </summary>
public sealed class ElectionNode(string name, IReadOnlyList<string> peers, int port = 5000)
{
    private const string StateFile = "election.state";

    private DateTimeOffset _lastHeartbeat;

    public string Name { get; } = name;

    public int CurrentTerm { get; private set; }

    public string? VotedFor { get; private set; }

    public ElectionRole Role { get; private set; } = ElectionRole.Follower;

    public string? CurrentLeader { get; private set; }

    public async Task RunAsync(SimHost host)
    {
        Role = ElectionRole.Follower;
        CurrentLeader = null;
        await LoadStateAsync(host);
        _lastHeartbeat = host.Clock.GetUtcNow();

        using var listener = host.Listen(port);
        var serverTask = host.RunTaskAsync(() => AcceptLoopAsync(host, listener));

        try
        {
            while (!host.ShutdownToken.IsCancellationRequested)
            {
                if (Role == ElectionRole.Leader)
                {
                    await SendHeartbeatRoundAsync(host);
                    await host.DelayAsync(TimeSpan.FromMilliseconds(50));
                }
                else
                {
                    var timeout = host.Random.NextTimeSpan(TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(300));
                    await host.DelayAsync(TimeSpan.FromMilliseconds(40));

                    if (host.Clock.GetUtcNow() - _lastHeartbeat >= timeout)
                    {
                        await RunElectionAsync(host);
                    }
                }
            }
        }
        finally
        {
            await serverTask;
        }
    }

    private async Task AcceptLoopAsync(SimHost host, SimListener listener)
    {
        while (!host.ShutdownToken.IsCancellationRequested)
        {
            SimStream stream;
            try
            {
                stream = await listener.AcceptAsync(host.ShutdownToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            _ = host.RunTaskAsync(() => HandleRpcAsync(host, stream));
        }
    }

    private async Task HandleRpcAsync(SimHost host, SimStream stream)
    {
        using (stream)
        {
            try
            {
                var buffer = new byte[256];
                var read = await stream.ReadAsync(buffer, host.ShutdownToken);
                if (read == 0)
                {
                    return;
                }

                var message = Encoding.UTF8.GetString(buffer, 0, read);
                var reply = await ProcessMessageAsync(host, message);
                await stream.WriteAsync(Encoding.UTF8.GetBytes(reply), host.ShutdownToken);
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
        }
    }

    private async Task<string> ProcessMessageAsync(SimHost host, string message)
    {
        var parts = message.Split('|');
        if (parts.Length < 3 || !int.TryParse(parts[1], CultureInfo.InvariantCulture, out var term))
        {
            return $"ERR|{CurrentTerm}";
        }

        var sender = parts[2];
        if (term > CurrentTerm)
        {
            CurrentTerm = term;
            VotedFor = null;
            Role = ElectionRole.Follower;
            await SaveStateAsync(host);
        }

        if (parts[0] == "HB")
        {
            if (term >= CurrentTerm)
            {
                Role = ElectionRole.Follower;
                CurrentLeader = sender;
                _lastHeartbeat = host.Clock.GetUtcNow();
                return $"ACK|{CurrentTerm}";
            }

            return $"NACK|{CurrentTerm}";
        }

        if (parts[0] == "VOTE")
        {
            if (term == CurrentTerm && (VotedFor is null || VotedFor == sender))
            {
                VotedFor = sender;
                _lastHeartbeat = host.Clock.GetUtcNow();
                await SaveStateAsync(host);
                return $"YES|{CurrentTerm}";
            }

            return $"NO|{CurrentTerm}";
        }

        return $"ERR|{CurrentTerm}";
    }

    private async Task RunElectionAsync(SimHost host)
    {
        CurrentTerm++;
        VotedFor = Name;
        Role = ElectionRole.Candidate;
        CurrentLeader = null;
        _lastHeartbeat = host.Clock.GetUtcNow();
        await SaveStateAsync(host);

        var electionTerm = CurrentTerm;
        var votes = 1; // self-vote
        var majority = (peers.Count + 1) / 2 + 1;

        var tasks = peers.Select(peer => SendRpcAsync(host, peer, $"VOTE|{electionTerm}|{Name}")).ToArray();
        var replies = await Task.WhenAll(tasks);

        if (Role != ElectionRole.Candidate || CurrentTerm != electionTerm)
        {
            return;
        }

        foreach (var reply in replies)
        {
            if (reply is null)
            {
                continue;
            }

            var parts = reply.Split('|');
            if (parts.Length >= 2 && int.TryParse(parts[1], CultureInfo.InvariantCulture, out var peerTerm) && peerTerm > CurrentTerm)
            {
                CurrentTerm = peerTerm;
                VotedFor = null;
                Role = ElectionRole.Follower;
                await SaveStateAsync(host);
                return;
            }

            if (parts[0] == "YES")
            {
                votes++;
            }
        }

        if (votes >= majority)
        {
            Role = ElectionRole.Leader;
            CurrentLeader = Name;
        }
    }

    private async Task SendHeartbeatRoundAsync(SimHost host)
    {
        var term = CurrentTerm;
        var acks = 1; // self
        var majority = (peers.Count + 1) / 2 + 1;

        var tasks = peers.Select(peer => SendRpcAsync(host, peer, $"HB|{term}|{Name}")).ToArray();
        var replies = await Task.WhenAll(tasks);

        foreach (var reply in replies)
        {
            if (reply is null)
            {
                continue;
            }

            var parts = reply.Split('|');
            if (parts.Length >= 2 && int.TryParse(parts[1], CultureInfo.InvariantCulture, out var peerTerm) && peerTerm > CurrentTerm)
            {
                CurrentTerm = peerTerm;
                VotedFor = null;
                Role = ElectionRole.Follower;
                CurrentLeader = null;
                await SaveStateAsync(host);
                return;
            }

            if (parts[0] == "ACK")
            {
                acks++;
            }
        }

        // Step down if we lost contact with a majority (prevents stale partitioned leader).
        if (acks < majority)
        {
            Role = ElectionRole.Follower;
            CurrentLeader = null;
        }
    }

    private async Task<string?> SendRpcAsync(SimHost host, string peer, string payload)
    {
        try
        {
            using var cts = new CancellationTokenSource();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(host.ShutdownToken, cts.Token);
            var timeoutTask = host.DelayAsync(TimeSpan.FromMilliseconds(80), linked.Token);
            var rpcTask = ExecuteRpcAsync(host, peer, payload, linked.Token);

            var finished = await Task.WhenAny(rpcTask, timeoutTask);
            if (finished == rpcTask)
            {
                cts.Cancel();
                return await rpcTask;
            }

            cts.Cancel();
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task<string?> ExecuteRpcAsync(SimHost host, string peer, string payload, CancellationToken ct)
    {
        using var stream = await host.ConnectAsync(peer, port, ct);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(payload), ct);
        var buf = new byte[128];
        var read = await stream.ReadAsync(buf, ct);
        return read == 0 ? null : Encoding.UTF8.GetString(buf, 0, read);
    }

    private async Task LoadStateAsync(SimHost host)
    {
        if (!host.FileSystem.Exists(StateFile))
        {
            return;
        }

        var text = await host.FileSystem.ReadAllTextAsync(StateFile, host.ShutdownToken);
        var parts = text.Split('|');
        if (parts.Length >= 2 && int.TryParse(parts[0], CultureInfo.InvariantCulture, out var term))
        {
            CurrentTerm = term;
            VotedFor = string.IsNullOrEmpty(parts[1]) ? null : parts[1];
        }
    }

    private Task SaveStateAsync(SimHost host)
        => host.FileSystem.WriteAllTextAsync(StateFile, $"{CurrentTerm}|{VotedFor ?? string.Empty}", flush: true, host.ShutdownToken);
}
