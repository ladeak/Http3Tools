using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Channels;
using CHttpServer.Quic.Data;
using CHttpServer.Quic.Packets;

namespace CHttpServer.Quic;

internal sealed class QuicPacketWriter
{
    private struct Packet
    {
        public EndPoint EndPoint { get; set; }
        public required PooledArrayOwner Raw { get; init; }
    }

    private readonly Socket? _socket;
    private PacketNumberSpaces _sendingPacketNumberSpace = new();
    private Channel<Packet> _channel = Channel.CreateUnbounded<Packet>(new UnboundedChannelOptions() { SingleReader = true, AllowSynchronousContinuations = false });

    public QuicPacketWriter()
    {
    }

    public QuicPacketWriter(Socket socket)
    {
        _socket = socket;
    }

    public async Task Run(CancellationToken token = default)
    {
        if (_socket is null)
            throw new InvalidOperationException("Socket is null");
        token.Register(() => _channel.Writer.Complete());
        await foreach (var item in _channel.Reader.ReadAllAsync(token))
        {
            try
            {
                await _socket.SendToAsync(item.Raw.Memory, item.EndPoint, token);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.MessageSize)
            {
                // Verification: The kernel rejected the packet because it exceeds 
                // the Path MTU and cannot be sent unfragmented.
                Debug.WriteLine("Packet too large for path MTU!"); // TODO handle
            }
            item.Raw.Dispose();
        }
    }

    internal void SendHandshake(ServerHandshakePacket handshakePacket, PooledArrayOwner handshakeCryptoFrame, ReadOnlySpan<byte> serverTrafficSecret, EndPoint address)
    {
        var serverPacketNumber = _sendingPacketNumberSpace.Handshake++;
        handshakePacket = handshakePacket with { PacketNumber = serverPacketNumber };
        SerializeHandshakePacket(handshakePacket, handshakeCryptoFrame, serverTrafficSecret);
        _channel.Writer.TryWrite(new() { Raw = handshakePacket.Raw, EndPoint = address });
    }

    internal void SendInitialPacket(ServerInitialPacket serverInitialPacket, PooledArrayOwner initialCryptoFrame, PooledArrayOwner ackFrame, EndPoint address)
    {
        var serverPacketNumber = _sendingPacketNumberSpace.Initial++;
        serverInitialPacket = serverInitialPacket with { PacketNumber = serverPacketNumber };
        SerializeInitialPacket(serverInitialPacket, initialCryptoFrame, ackFrame);
        _channel.Writer.TryWrite(new() { Raw = serverInitialPacket.Raw, EndPoint = address });
    }

    internal static int SerializeInitialPacket(ServerInitialPacket initialPacket, PooledArrayOwner cryptoFrame, PooledArrayOwner ackFrame)
    {
        ReadOnlySpan<byte> serverInLabel = [0x00, 0x20, 0x0f, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x73, 0x65, 0x72, 0x76, 0x65, 0x72, 0x20, 0x69, 0x6e, 0x00];
        return SerializeInitialPacket(initialPacket, cryptoFrame, ackFrame, serverInLabel);
    }

    /// <summary>
    /// Serialzies an initial packet to the destination.
    /// Initial Packet {
    ///   Header Form (1) = 1,
    ///   Fixed Bit(1) = 1,
    ///   Long Packet Type(2) = 0x00,
    ///   Reserved Bits(2),
    ///   Packet Number Length(2),
    ///   Version (32),
    ///   Destination Connection ID Length(8),
    ///   Destination Connection ID(0..160),
    ///   Source Connection ID Length(8),
    ///   Source Connection ID(0..160),
    ///   Token Length(i),
    ///   Token(..),
    ///   Length(i),
    ///   Packet Number(8..32),
    ///   Packet Payload(8..),
    /// }
    /// </summary>
    /// <param name="initialPacket"></param>
    /// <param name="cryptoFrame"></param>
    /// <param name="ackFrame"></param>
    /// <returns>The length of the serialized packet.</returns>
    internal static int SerializeInitialPacket(ServerInitialPacket initialPacket, PooledArrayOwner cryptoFrame, PooledArrayOwner ackFrame, ReadOnlySpan<byte> label)
    {
        // Max Longer header size 60 (given empty token)
        var destination = initialPacket.Raw.Span;
        var buffer = destination;
        Debug.Assert(buffer.Length > 60 + cryptoFrame.Length + ackFrame.Length);

        // PacketNumberLength is always 1, hence one less value.
        var packetNumber = initialPacket.PacketNumber;
        var packetNumberLength = VariableLenghtIntegerDecoder.GetLength(packetNumber);
        Debug.Assert(packetNumberLength == 1);
        buffer[0] = 0b1100_0000; // PacketNumberLength-1 is hardcoded here.
        buffer = buffer[1..];

        // Version: one.
        BinaryPrimitives.WriteUInt32BigEndian(buffer, 1);
        buffer = buffer[4..];

        // Destination Connection Id (Length and value)
        VariableLenghtIntegerDecoder.TryWrite(buffer, initialPacket.DestinationConnectionId.Length, out var writtenCount);
        Debug.Assert(writtenCount == 1);
        buffer = buffer[1..];
        initialPacket.DestinationConnectionId.Span.CopyTo(buffer);
        buffer = buffer[initialPacket.DestinationConnectionId.Length..];

        // Source Connection Id (Length and value)
        VariableLenghtIntegerDecoder.TryWrite(buffer, initialPacket.SourceConnectionId.Length, out writtenCount);
        Debug.Assert(writtenCount == 1);
        buffer = buffer[1..];
        initialPacket.SourceConnectionId.Span.CopyTo(buffer);
        buffer = buffer[initialPacket.SourceConnectionId.Length..];

        // Token Length must be zero when sent by the server
        buffer[0] = 0;
        buffer = buffer[1..];

        // Length: 1200 bytes required for initial frame.
        var allFramesLength = int.Max(cryptoFrame.Length + ackFrame.Length, 1200);
        var length = packetNumberLength + allFramesLength + 16; // 16 is the tag length after encoding.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, buffer.Length);
        VariableLenghtIntegerDecoder.TryWrite(buffer, length, out writtenCount);
        buffer = buffer[writtenCount..];
        Span<byte> headerProtectionSampleBase = buffer; // After the length, offset 4 is added later.

        // Prepare server initial secret
        Span<byte> serverInitialSecret = stackalloc byte[32];
        QuicProtection.CalculateHeaderProtectionMask(initialPacket.OriginalDestinationConnectionId.Span, label, serverInitialSecret);

        // Packet protecion keys
        Span<byte> packetKey = stackalloc byte[16];
        Span<byte> ivPacketProtection = stackalloc byte[12];
        QuicProtection.GetPacketProtectionIV(serverInitialSecret, packetKey, ivPacketProtection);

        // Packet Number
        VariableLenghtIntegerDecoder.TryWrite(buffer, packetNumber, out packetNumberLength);
        Span<byte> packetNumberSerialized = buffer[..packetNumberLength];
        buffer = buffer[packetNumberLength..];

        // AEAD Packet encryption
        // XOR last bytes of IV with packet number
        Span<byte> nonce = ivPacketProtection;
        for (int i = 0; i < packetNumberLength; i++)
            nonce[12 - packetNumberLength + i] ^= packetNumberSerialized[i];

        // Encrypt payload (in-place)
        // Tag is written at the end of the encrypted data. Length of the encrypted data is the same as the input.
        // Associated data is the unencrypted long header
        cryptoFrame.Span.CopyTo(buffer);
        ackFrame.Span.CopyTo(buffer.Slice(cryptoFrame.Span.Length));
        Span<byte> packetPayload = buffer.Slice(0, allFramesLength);
        if (cryptoFrame.Length + ackFrame.Length < 1200)
            packetPayload[(cryptoFrame.Length + ackFrame.Length)..].Clear();

        using var aesgcm = new AesGcm(packetKey, tagSizeInBytes: 16);
        aesgcm.Encrypt(nonce, packetPayload,
            packetPayload,
            tag: buffer.Slice(allFramesLength, 16),
            associatedData: destination[..(destination.Length - buffer.Length)]);
        buffer = buffer[(allFramesLength + 16)..]; // Tag size is 16 bytes.

        // Apply Header Protection
        Span<byte> mask = stackalloc byte[16];
        QuicProtection.GenerateHpMask<TlsAes128GcmSha256>(serverInitialSecret, headerProtectionSampleBase[4..20], mask);

        // Protect the packet number and the packet number length.
        destination[0] ^= (byte)(mask[0] & 0x0F);
        for (int i = 0; i < packetNumberLength; i++)
            packetNumberSerialized[i] ^= mask[i + 1];

        initialPacket.Raw.Length = destination.Length - buffer.Length;
        return initialPacket.Raw.Length;
    }


    /// <summary>
    /// Serialzies an initial packet to the destination.
    /// Handshake Packet {
    ///   Header Form (1) = 1,
    ///   Fixed Bit(1) = 1,
    ///   Long Packet Type(2) = 0x02,
    ///   Reserved Bits(2),
    ///   Packet Number Length(2),
    ///   Version (32),
    ///   Destination Connection ID Length(8),
    ///   Destination Connection ID(0..160),
    ///   Source Connection ID Length(8),
    ///   Source Connection ID(0..160),
    ///   Length(i),
    ///   Packet Number(8..32),
    ///   Packet Payload(8..),
    /// }
    /// </summary>
    /// <param name="serverHandshakePacket"></param>
    /// <param name="frame"></param>
    /// <returns>The length of the serialized packet.</returns>
    internal static int SerializeHandshakePacket(ServerHandshakePacket serverHandshakePacket, PooledArrayOwner frame, ReadOnlySpan<byte> serverTrafficSecret)
    {
        // Max Longer header size 59 
        var destination = serverHandshakePacket.Raw.Span;
        var buffer = destination;
        Debug.Assert(buffer.Length > 59 + frame.Length);

        // PacketNumberLength is always 1, hence one less value.
        var packetNumber = serverHandshakePacket.PacketNumber;
        var packetNumberLength = VariableLenghtIntegerDecoder.GetLength(packetNumber);
        Debug.Assert(packetNumberLength == 1);
        buffer[0] = 0b1110_0000; // PacketNumberLength-1 is hardcoded here.
        buffer = buffer[1..];

        // Version: one.
        BinaryPrimitives.WriteUInt32BigEndian(buffer, 1);
        buffer = buffer[4..];

        // Destination Connection Id (Length and value)
        VariableLenghtIntegerDecoder.TryWrite(buffer, serverHandshakePacket.DestinationConnectionId.Length, out var writtenCount);
        Debug.Assert(writtenCount == 1);
        buffer = buffer[1..];
        serverHandshakePacket.DestinationConnectionId.Span.CopyTo(buffer);
        buffer = buffer[serverHandshakePacket.DestinationConnectionId.Length..];

        // Source Connection Id (Length and value)
        VariableLenghtIntegerDecoder.TryWrite(buffer, serverHandshakePacket.SourceConnectionId.Length, out writtenCount);
        Debug.Assert(writtenCount == 1);
        buffer = buffer[1..];
        serverHandshakePacket.SourceConnectionId.Span.CopyTo(buffer);
        buffer = buffer[serverHandshakePacket.SourceConnectionId.Length..];

        // Length
        var length = packetNumberLength + frame.Length + 16; // 16 is the tag length after encoding.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, buffer.Length);
        VariableLenghtIntegerDecoder.TryWrite(buffer, length, out writtenCount);
        buffer = buffer[writtenCount..];
        Span<byte> headerProtectionSampleBase = buffer; // After the length, offset 4 is added later.

        Span<byte> packetKey = stackalloc byte[16];
        Span<byte> ivPacketProtection = stackalloc byte[12];
        QuicProtection.GetPacketProtectionIV(serverTrafficSecret, packetKey, ivPacketProtection);

        // Packet Number
        VariableLenghtIntegerDecoder.TryWrite(buffer, packetNumber, out packetNumberLength);
        Span<byte> packetNumberSerialized = buffer[..packetNumberLength];
        buffer = buffer[packetNumberLength..];

        // AEAD Packet encryption
        // XOR last bytes of IV with packet number
        Span<byte> nonce = ivPacketProtection;
        for (int i = 0; i < packetNumberLength; i++)
            nonce[12 - packetNumberLength + i] ^= packetNumberSerialized[i];

        // Encrypt payload (in-place)
        // Tag is written at the end of the encrypted data. Length of the encrypted data is the same as the input.
        // Associated data is the unencrypted long header
        frame.Span.CopyTo(buffer);
        Span<byte> packetPayload = buffer.Slice(0, frame.Length);
        using var aesgcm = new AesGcm(packetKey, tagSizeInBytes: 16);
        aesgcm.Encrypt(nonce, packetPayload,
            buffer[..(frame.Length)],
            tag: buffer.Slice(frame.Length, 16),
            associatedData: destination[..(destination.Length - buffer.Length)]);
        buffer = buffer[(frame.Length + 16)..]; // Tag size is 16 bytes.

        Span<byte> mask = stackalloc byte[16];
        QuicProtection.GenerateHpMask<TlsAes128GcmSha256>(serverTrafficSecret, headerProtectionSampleBase[4..20], mask);

        // Protect the packet number and the packet number length.
        destination[0] ^= (byte)(mask[0] & 0x0F);
        for (int i = 0; i < packetNumberLength; i++)
            packetNumberSerialized[i] ^= mask[i + 1];

        serverHandshakePacket.Raw.Length = destination.Length - buffer.Length;
        return serverHandshakePacket.Raw.Length;
    }
}
