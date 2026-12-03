using System.IO.Pipelines;
using Faultline.Interception;
using Faultline.Network;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http.Features;

namespace Faultline.AspNetCore;

/// <summary>
/// Kestrel <see cref="ConnectionContext"/> backed by a Faultline in-memory <see cref="SimStream"/>.
/// </summary>
public sealed class SimConnectionContext : ConnectionContext
{
    private readonly SimStream _stream;
    private readonly PipeReader _input;
    private readonly PipeWriter _output;
    private readonly CancellationTokenSource _closedCts = new();
    private bool _disposed;

    public SimConnectionContext(string connectionId, SimStream stream)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        ArgumentNullException.ThrowIfNull(stream);

        ConnectionId = connectionId;
        _stream = stream;
        _input = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        _output = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));
        Transport = new SimDuplexPipe(_input, _output);
        ConnectionClosed = _closedCts.Token;
    }

    public override string ConnectionId { get; set; }

    public override IFeatureCollection Features { get; } = new FeatureCollection();

    public override IDictionary<object, object?> Items { get; set; } = new Dictionary<object, object?>();

    public override IDuplexPipe Transport { get; set; }

    public override void Abort(ConnectionAbortedException abortReason)
    {
        if (!_closedCts.IsCancellationRequested)
        {
            _closedCts.Cancel();
        }

        _stream.Dispose();
    }

    public override async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (!_closedCts.IsCancellationRequested)
        {
            await SimTimeHooks.CancelAsync(_closedCts);
        }

        await _input.CompleteAsync();
        await _output.CompleteAsync();
        await _stream.DisposeAsync();
        _closedCts.Dispose();
        await base.DisposeAsync();
    }

    private sealed class SimDuplexPipe(PipeReader input, PipeWriter output) : IDuplexPipe
    {
        public PipeReader Input { get; } = input;

        public PipeWriter Output { get; } = output;
    }
}
