using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Faultline.Network;

/// <summary>
/// RFC 9113 HTTP/2 frame type identifiers.
/// </summary>
public enum SimHttp2FrameType : byte
{
    Data = 0x0,
    Headers = 0x1,
    Priority = 0x2,
    RstStream = 0x3,
    Settings = 0x4,
    PushPromise = 0x5,
    Ping = 0x6,
    GoAway = 0x7,
    WindowUpdate = 0x8,
    Continuation = 0x9,
}

/// <summary>
/// RFC 9113 HTTP/2 frame flags.
/// </summary>
[Flags]
public enum SimHttp2FrameOptions : byte
{
    None = 0x0,
    EndStreamOrAck = 0x1,
    EndHeaders = 0x4,
    Padded = 0x8,
    Priority = 0x20,
}

/// <summary>
/// Represents a single RFC 9113 HTTP/2 frame.
/// </summary>
public readonly record struct SimHttp2Frame(
    SimHttp2FrameType Type,
    SimHttp2FrameOptions Flags,
    int StreamId,
    ImmutableArray<byte> Payload);

/// <summary>
/// Reads and writes RFC 9113 HTTP/2 frames over a <see cref="Stream"/> (such as <see cref="SimStream"/>).
/// </summary>
public static class SimHttp2FrameCodec
{
    public const int FrameHeaderSize = 9;
    public const int DefaultMaxFrameSize = 16_384;

    /// <summary>
    /// 24-byte RFC 9113 HTTP/2 client connection preface (<c>PRI * HTTP/2.0\r\n\r\nSM\r\n\r\n</c>).
    /// </summary>
    public static ReadOnlySpan<byte> ConnectionPreface => "PRI * HTTP/2.0\r\n\r\nSM\r\n\r\n"u8;

    public static async ValueTask<SimHttp2Frame?> ReadFrameAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var header = new byte[FrameHeaderSize];
        var filled = 0;
        while (filled < FrameHeaderSize)
        {
            var read = await stream.ReadAsync(header.AsMemory(filled, FrameHeaderSize - filled), cancellationToken);
            if (read == 0)
            {
                if (filled == 0)
                {
                    return null;
                }

                throw new EndOfStreamException("Unexpected EOF while reading HTTP/2 frame header.");
            }

            filled += read;
        }

        var length = (header[0] << 16) | (header[1] << 8) | header[2];
        var rawType = header[3];
        var type = Enum.IsDefined(typeof(SimHttp2FrameType), rawType)
            ? (SimHttp2FrameType)rawType
            : SimHttp2FrameType.Priority;
        var flags = (SimHttp2FrameOptions)header[4];
        var streamId = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(5, 4)) & 0x7FFF_FFFF;

        var payload = length == 0 ? [] : new byte[length];
        var payloadRead = 0;
        while (payloadRead < length)
        {
            var read = await stream.ReadAsync(payload.AsMemory(payloadRead, length - payloadRead), cancellationToken);
            if (read == 0)
            {
                throw new EndOfStreamException("Unexpected EOF while reading HTTP/2 frame payload.");
            }

            payloadRead += read;
        }

        return new SimHttp2Frame(type, flags, streamId, [.. payload]);
    }

    public static ValueTask WriteFrameAsync(Stream stream, SimHttp2Frame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var payload = frame.Payload.IsDefault ? ImmutableArray<byte>.Empty : frame.Payload;
        var packet = new byte[FrameHeaderSize + payload.Length];

        packet[0] = checked((byte)((payload.Length >> 16) & 0xFF));
        packet[1] = checked((byte)((payload.Length >> 8) & 0xFF));
        packet[2] = checked((byte)(payload.Length & 0xFF));
        packet[3] = (byte)frame.Type;
        packet[4] = (byte)frame.Flags;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(5, 4), frame.StreamId & 0x7FFF_FFFF);

        if (payload.Length > 0)
        {
            payload.CopyTo(packet, FrameHeaderSize);
        }

        return stream.WriteAsync(packet, cancellationToken);
    }

    public static SimHttp2Frame CreateSettingsFrame(bool ack = false, params (ushort Id, uint Value)[] settings)
    {
        if (ack)
        {
            return new SimHttp2Frame(SimHttp2FrameType.Settings, SimHttp2FrameOptions.EndStreamOrAck, StreamId: 0, []);
        }

        var payload = new byte[settings.Length * 6];
        for (var i = 0; i < settings.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(i * 6, 2), settings[i].Id);
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan((i * 6) + 2, 4), settings[i].Value);
        }

        return new SimHttp2Frame(SimHttp2FrameType.Settings, SimHttp2FrameOptions.None, StreamId: 0, [.. payload]);
    }

    public static SimHttp2Frame CreateWindowUpdateFrame(int streamId, int increment)
    {
        var payload = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(payload, increment & 0x7FFF_FFFF);
        return new SimHttp2Frame(SimHttp2FrameType.WindowUpdate, SimHttp2FrameOptions.None, streamId, [.. payload]);
    }

    public static SimHttp2Frame CreatePingFrame(ReadOnlySpan<byte> opaqueData, bool ack = false)
    {
        var payload = new byte[8];
        opaqueData[..Math.Min(8, opaqueData.Length)].CopyTo(payload);
        return new SimHttp2Frame(
            SimHttp2FrameType.Ping,
            ack ? SimHttp2FrameOptions.EndStreamOrAck : SimHttp2FrameOptions.None,
            StreamId: 0,
            [.. payload]);
    }

    public static SimHttp2Frame CreateRstStreamFrame(int streamId, uint errorCode)
    {
        var payload = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(payload, errorCode);
        return new SimHttp2Frame(SimHttp2FrameType.RstStream, SimHttp2FrameOptions.None, streamId, [.. payload]);
    }

    public static SimHttp2Frame CreateGoAwayFrame(int lastStreamId, uint errorCode)
    {
        var payload = new byte[8];
        BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(0, 4), lastStreamId & 0x7FFF_FFFF);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4, 4), errorCode);
        return new SimHttp2Frame(SimHttp2FrameType.GoAway, SimHttp2FrameOptions.None, StreamId: 0, [.. payload]);
    }

    public static ReadOnlySpan<byte> UnwrapDataPayload(SimHttp2Frame frame)
    {
        var span = frame.Payload.AsSpan();
        if ((frame.Flags & SimHttp2FrameOptions.Padded) == 0)
        {
            return span;
        }

        if (span.Length == 0)
        {
            throw new InvalidDataException("Padded HTTP/2 DATA frame missing pad length.");
        }

        var padLength = span[0];
        if (1 + padLength > span.Length)
        {
            throw new InvalidDataException("HTTP/2 DATA frame pad length exceeds payload size.");
        }

        return span.Slice(1, span.Length - 1 - padLength);
    }

    public static ReadOnlySpan<byte> UnwrapHeaderBlockFragment(SimHttp2Frame frame)
    {
        var span = frame.Payload.AsSpan();
        var offset = 0;
        var padLength = 0;

        if ((frame.Flags & SimHttp2FrameOptions.Padded) != 0)
        {
            if (span.Length < 1)
            {
                throw new InvalidDataException("Padded HTTP/2 HEADERS frame missing pad length.");
            }

            padLength = span[0];
            offset += 1;
        }

        if ((frame.Flags & SimHttp2FrameOptions.Priority) != 0)
        {
            offset += 5;
        }

        if (offset + padLength > span.Length)
        {
            throw new InvalidDataException("HTTP/2 HEADERS frame padding/priority exceeds payload size.");
        }

        return span.Slice(offset, span.Length - offset - padLength);
    }
}
