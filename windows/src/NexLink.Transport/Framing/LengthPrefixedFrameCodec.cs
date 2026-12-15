using System.Buffers;
using System.Buffers.Binary;
using NexLink.Core.Protocol;

namespace NexLink.Transport.Framing;

public static class LengthPrefixedFrameCodec
{
    public static async Task WriteEnvelopeAsync(Stream stream, ProtocolEnvelope envelope, CancellationToken ct = default)
    {
        byte[] payloadBytes = NexLinkJson.SerializeToUtf8Bytes(envelope);
        await WriteFrameBytesAsync(stream, payloadBytes, ct);
    }

    public static async Task WriteJsonObjectAsync<T>(Stream stream, T obj, CancellationToken ct = default)
    {
        byte[] payloadBytes = NexLinkJson.SerializeToUtf8Bytes(obj);
        await WriteFrameBytesAsync(stream, payloadBytes, ct);
    }

    public static async Task WriteFrameBytesAsync(Stream stream, ReadOnlyMemory<byte> payload, CancellationToken ct = default)
    {
        if (payload.Length <= 0 || payload.Length > ProtocolConstants.MaxControlFrameBytes)
            throw new InvalidDataException($"Frame length {payload.Length} exceeds protocol bounds.");

        byte[] header = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)payload.Length);
        await stream.WriteAsync(header, ct);
        await stream.WriteAsync(payload, ct);
        await stream.FlushAsync(ct);
    }

    public static async Task<ProtocolEnvelope?> ReadEnvelopeAsync(Stream stream, CancellationToken ct = default)
    {
        byte[]? rentedBuffer = null;
        try
        {
            int length = await ReadFrameHeaderAsync(stream, ct);
            if (length == 0) return null; // Graceful EOF

            rentedBuffer = ArrayPool<byte>.Shared.Rent(length);
            await stream.ReadExactlyAsync(rentedBuffer.AsMemory(0, length), ct);
            return NexLinkJson.Deserialize<ProtocolEnvelope>(rentedBuffer.AsSpan(0, length));
        }
        finally
        {
            if (rentedBuffer is not null)
                ArrayPool<byte>.Shared.Return(rentedBuffer);
        }
    }

    public static async Task<T?> ReadJsonObjectAsync<T>(Stream stream, CancellationToken ct = default)
    {
        byte[]? rentedBuffer = null;
        try
        {
            int length = await ReadFrameHeaderAsync(stream, ct);
            if (length == 0) return default;

            rentedBuffer = ArrayPool<byte>.Shared.Rent(length);
            await stream.ReadExactlyAsync(rentedBuffer.AsMemory(0, length), ct);
            return NexLinkJson.Deserialize<T>(rentedBuffer.AsSpan(0, length));
        }
        finally
        {
            if (rentedBuffer is not null)
                ArrayPool<byte>.Shared.Return(rentedBuffer);
        }
    }

    private static async Task<int> ReadFrameHeaderAsync(Stream stream, CancellationToken ct)
    {
        byte[] header = new byte[4];
        int totalRead = 0;
        while (totalRead < 4)
        {
            int read = await stream.ReadAsync(header.AsMemory(totalRead, 4 - totalRead), ct);
            if (read == 0)
            {
                if (totalRead == 0) return 0; // Clean EOF between frames
                throw new EndOfStreamException("Unexpected EOF inside frame length header.");
            }
            totalRead += read;
        }

        uint length = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (length == 0 || length > ProtocolConstants.MaxControlFrameBytes)
            throw new InvalidDataException($"Invalid control frame size: {length} bytes.");

        return (int)length;
    }
}
