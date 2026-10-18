using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using static CHttpServer.Quic.ArrayPoolManager;
using TlsResult = (CHttpServer.Quic.ArrayPoolManager.PooledArrayOwner InitialCryptoFrame,
    CHttpServer.Quic.ArrayPoolManager.PooledArrayOwner HandshakeCryptoFrame,
    CHttpServer.Quic.TransportParameters ClientParameters,
    byte[] TlsTrafficSecret);

namespace CHttpServer.Quic;

internal readonly struct ConnectionId(string ConnectionId, long SequenceNumber);

internal ref struct ServerInitialPacket
{
    public ulong PacketNumber { get; init; }
    public ReadOnlyMemory<byte> DestinationConnectionId { get; init; }
    public ReadOnlyMemory<byte> SourceConnectionId { get; init; }
    public int PayloadOffset { get; set; }
    public int PayloadLength { get; set; }
    public required PooledArrayOwner Raw { get; init; }
}

internal ref struct InitialPacket
{
    public required bool IsParsed { get; init; }
    public required bool IsCompleted { get; init; }
    public ulong PacketNumber { get; init; }
    public ReadOnlyMemory<byte> DestinationConnectionId { get; init; }
    public ReadOnlyMemory<byte> SourceConnectionId { get; init; }
    public int PayloadOffset { get; set; }
    public int PayloadLength { get; set; }
    public required QMemory Raw { get; init; }
}

internal ref struct ServerHandshakePacket
{
    public ulong PacketNumber { get; init; }
    public ReadOnlyMemory<byte> DestinationConnectionId { get; init; }
    public ReadOnlyMemory<byte> SourceConnectionId { get; init; }
    public int PayloadOffset { get; set; }
    public int PayloadLength { get; set; }
    public PooledArrayOwner Raw { get; init; }
}

internal struct PacketNumberSpaces
{
    public ulong Initial { get; set; }
    public ulong Handshake { get; set; }
    public ulong ApplicationData { get; set; }
}

public sealed class QuicConnection
{
    internal StreamIdCounter StreamIdCounter { get; } = new();

    internal HashSet<ConnectionId> ConnectionIds { get; } = new();
    internal long _nextConnectionId;
    private readonly EndPoint _clientAddress;
    private PacketNumberSpaces _receivingPacketNumberSpace = new();
    private readonly TransportParameters _serverParameters;
    private TransportParameters? _clientParameters;
    private readonly byte[] _serverConnectionId;
    private byte[]? _clientConnectionId;
    private readonly QuicPacketWriter _quicPacketWriter;
    private readonly X509Certificate2 _certificate;
    private readonly CryptoOffsetBuffer _cryptoOffsetBuffer;

    internal QuicConnection(SocketReceiveFromResult receiveFromResult,
        QuicPacketWriter quicPacketWriter,
        X509Certificate2 certificate,
        ArrayPoolManager? memoryPool = null)
    {
        _clientAddress = receiveFromResult.RemoteEndPoint;
        _serverConnectionId = Guid.NewGuid().ToByteArray();
        _serverParameters = new()
        {
            InitialSourceConnectionId = _serverConnectionId
        };
        _quicPacketWriter = quicPacketWriter;
        _certificate = certificate;
        _cryptoOffsetBuffer = new();
    }

    internal TransportParameters? ClientTransportParameter => _clientParameters;

    public QuicStream OpenUnidirectionalStream()
    {
        return new QuicStream(StreamType.ServerInitiatedUnidirectional, this);
    }

    public QuicStream OpenBidirectionalStream()
    {
        return new QuicStream(StreamType.ServerInitiatedBidirectional, this);
    }

    public QuicStream AcceptStream()
    {
        return new QuicStream(StreamType.ClientInitiatedBidirectional, this); //TODO
    }

    internal static QuicConnection? CreateFromInitialPacket(QMemory packet, SocketReceiveFromResult receiveFromResult, QuicPacketWriter quicPacketWriter, X509Certificate2 certificate)
    {
        var payload = ParseClientInitialPacket(packet);
        var connection = new QuicConnection(receiveFromResult, quicPacketWriter, certificate);
        connection.ProcessFrames(payload);
        return connection;
    }

    internal static InitialPacket ParseClientInitialPacket(QMemory packet)
    {
        ReadOnlySpan<byte> clientInLabel = [0x00, 0x20, 0x0f, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x63, 0x6c, 0x69, 0x65, 0x6e, 0x74, 0x20, 0x69, 0x6e, 0x00];
        return ParseInitialPacket(packet, clientInLabel);
    }

    ///Initial Packet
    ///{
    ///    Header Form (1) = 1,
    ///    Fixed Bit(1) = 1,
    ///    Long Packet Type(2) = 0,
    ///    Reserved Bits(2),
    ///    Packet Number Length(2),
    ///    Version (32),
    ///    Destination Connection ID Length(8),
    ///    Destination Connection ID(0..160),
    ///    Source Connection ID Length(8),
    ///    Source Connection ID(0..160),
    ///    Token Length(i),
    ///    Token(..),
    ///    Length(i),
    ///    Packet Number(8..32),
    ///    Packet Payload(8..),
    ///}
    internal static InitialPacket ParseInitialPacket(QMemory packet, ReadOnlySpan<byte> clientInLabel)
    {
        // Initial packet's datagram size must be at least 1200 bytes.
        var buffer = packet.Span;
        if (buffer.Length < 1200)
            return new InitialPacket() { IsParsed = false, IsCompleted = true, Raw = packet, PacketNumber = 0 };
        uint version = BinaryPrimitives.ReadUInt32BigEndian(buffer[1..5]);
        Debug.Assert(1 == version);

        byte dcidLength = buffer[5];
        ReadOnlyMemory<byte> dcid = ReadOnlyMemory<byte>.Empty;
        int offset = 6;
        if (dcidLength > 0)
        {
            dcid = packet.Buffer.AsMemory(offset, dcidLength);
            offset += dcidLength;
        }
        byte scidLength = buffer[offset];
        offset++;
        ReadOnlyMemory<byte> scid = ReadOnlyMemory<byte>.Empty;
        if (scidLength > 0)
        {
            scid = packet.Buffer.AsMemory(offset, scidLength);
            offset += scidLength;
        }
        byte tokenLength = buffer[offset];
        offset++;
        ReadOnlySpan<byte> token = [];
        if (tokenLength > 0)
        {
            token = buffer.Slice(offset, tokenLength);
            offset += tokenLength;
        }
        if (!VariableLenghtIntegerDecoder.TryRead(buffer[offset..], out ulong length, out var packetLengthLength))
            throw new InvalidOperationException("Invalid length");

        var headerProtectionSampleOffset = offset + packetLengthLength + 4;
        var headerProtectionSample = buffer.Slice(headerProtectionSampleOffset, 16);

        Span<byte> clientInitialSecret = stackalloc byte[32];
        Span<byte> mask = stackalloc byte[16];
        QuicProtection.CalculateHeaderProtectionMask(dcid, clientInLabel, clientInitialSecret);
        QuicProtection.GenerateAesHpMask(clientInitialSecret, headerProtectionSample, mask);

        var unmaskedmaskHeader = mask[0] ^ buffer[0];

        // Write the unmasked value back
        buffer[0] = (byte)((buffer[0] & 0xF0) | (unmaskedmaskHeader & 0x0F));

        int reservedBits = (unmaskedmaskHeader & 0b000_1100) >> 2;
        int packetNumberLength = (unmaskedmaskHeader & 0b000_0011) + 1;

        // Packet number decoding: 1-4 bytes.
        for (int i = 0; i < packetNumberLength; i++)
            buffer[offset + packetLengthLength + i] = (byte)(buffer[offset + packetLengthLength + i] ^ mask[i + 1]);
        ReadOnlySpan<byte> packetNumber = buffer.Slice(offset + packetLengthLength, packetNumberLength);

        // Packet protecion
        Span<byte> packetKey = stackalloc byte[16];
        Span<byte> ivPacketProtection = stackalloc byte[12];
        QuicProtection.GetPacketProtectionIV(clientInitialSecret, packetKey, ivPacketProtection);

        // XOR last bytes of IV with packet number
        Span<byte> nonce = ivPacketProtection;
        for (int i = 0; i < packetNumberLength; i++)
            nonce[12 - packetNumberLength + i] ^= packetNumber[i];

        int packetPayloadStart = offset + packetLengthLength + packetNumberLength;
        int packetPayloadLength = checked((int)length) - packetNumberLength - 16;
        Span<byte> packetPayload = buffer.Slice(packetPayloadStart, packetPayloadLength);
        Span<byte> tag = buffer.Slice(offset + packetLengthLength + checked((int)length) - 16, 16);
        using var aesgcm = new AesGcm(packetKey, 16);
        aesgcm.Decrypt(nonce, packetPayload, tag, packetPayload, associatedData: buffer[0..(offset + packetLengthLength + packetNumberLength)]);
        return new InitialPacket()
        {
            IsParsed = true,
            IsCompleted = offset + packetLengthLength + checked((int)length) == buffer.Length,
            DestinationConnectionId = dcid,
            SourceConnectionId = scid,
            PacketNumber = ParsePacketNumber(packetNumber),
            PayloadOffset = packetPayloadStart,
            PayloadLength = packetPayloadLength,
            Raw = packet
        };
    }

    private static uint ParsePacketNumber(ReadOnlySpan<byte> packetNumber)
    {
        Span<byte> buffer = stackalloc byte[4];
        packetNumber.CopyTo(buffer[(4 - packetNumber.Length)..]);
        return BinaryPrimitives.ReadUInt32BigEndian(buffer);
    }

    private static ulong DecodePacketNumber(ulong largestPacketNumber, ReadOnlySpan<byte> truncatedPacketNumber, int packetNumberLenghtInBits)
    {
        var expectedPn = largestPacketNumber + 1;
        ulong pnWindow = 1UL << packetNumberLenghtInBits;
        var pnHalfWindow = pnWindow / 2;
        ulong pnMask = pnWindow - 1;

        // The incoming packet number should be greater than
        // expected_pn - pn_hwin and less than or equal to
        // expected_pn + pn_hwin
        // This means we cannot just strip the trailing bits from
        // expected_pn and add the truncated_pn because that might
        // yield a value outside the window.
        // The following code calculates a candidate value and
        // makes sure it's within the packet number window.
        // Note the extra checks to prevent overflow and underflow.
        var candidatePn = (expectedPn & ~pnMask) | BinaryPrimitives.ReadUInt32BigEndian(truncatedPacketNumber);
        var lowerEnd = expectedPn > pnHalfWindow ? expectedPn - pnHalfWindow : 0;
        if (candidatePn <= lowerEnd && candidatePn < (1 << 62) - pnWindow)
            return candidatePn + pnWindow;
        if (candidatePn > expectedPn + pnHalfWindow && candidatePn >= pnWindow)
            return candidatePn - pnWindow;
        return candidatePn;
    }

    private void ProcessFrames(InitialPacket packet)
    {
        _receivingPacketNumberSpace.Initial = packet.PacketNumber;
        _clientConnectionId = packet.SourceConnectionId.ToArray();
        var payload = packet.Raw.Buffer.AsSpan(packet.PayloadOffset, packet.PayloadLength);
        while (!payload.IsEmpty)
        {
            if (!VariableLenghtIntegerDecoder.TryRead(payload, out ulong frameType, out int consumed) || frameType > 0x1e)
                throw new InvalidOperationException("Invalid frame type");
            payload = payload[consumed..];
            packet.PayloadOffset += consumed;
            switch (frameType)
            {
                case 6:
                    ProcessCryptoFrame(ref payload, packet); break;
            }
        }
    }

    // CRYPTO Frame {
    //   Type(i) = 0x06,
    //   Offset(i),
    //   Length(i),
    //  Crypto Data(..),
    // }
    private void ProcessCryptoFrame(ref Span<byte> payload, InitialPacket clientInitialPacket)
    {
        if (!VariableLenghtIntegerDecoder.TryRead(payload, out ulong offset, out int consumedOffset))
            throw new InvalidOperationException("Invalid offset");

        if (!VariableLenghtIntegerDecoder.TryRead(payload[consumedOffset..], out ulong length, out var consumedLength))
            throw new InvalidOperationException("Invalid length");

        var orderedCryptoFrames = _cryptoOffsetBuffer.Append(checked((int)offset), new(clientInitialPacket.Raw,
            clientInitialPacket.PayloadOffset + consumedOffset + consumedLength, checked((int)length)));

        _serverParameters.OriginalDestinationConnectionId = clientInitialPacket.DestinationConnectionId;
        var cryptoResult = ProcessCryptoPayload(orderedCryptoFrames.Data, orderedCryptoFrames.Length);
        if (!cryptoResult.HasValue)
            return;
        var cryptoResponse = cryptoResult.Value;

        if (cryptoResponse.ClientParameters == null || clientInitialPacket.SourceConnectionId.Span.SequenceEqual(cryptoResponse.ClientParameters.InitialSourceConnectionId))
            ThrowInvalidSourceConnectionIdParameter();
        _clientParameters = cryptoResponse.ClientParameters;

        ServerInitialPacket serverInitialPacket = new()
        {
            SourceConnectionId = _serverConnectionId,
            DestinationConnectionId = clientInitialPacket.SourceConnectionId,
            Raw = ArrayPoolManager.Shared.Rent(QuicListener.MaxUpdMessageSize),
        };

        var ackFrame = CreateAckFrame(clientInitialPacket.PacketNumber, 0);
        _quicPacketWriter.SendInitialPacket(serverInitialPacket, cryptoResponse.InitialCryptoFrame, ackFrame, _clientAddress);
        cryptoResponse.InitialCryptoFrame.Dispose();

        ServerHandshakePacket handshakePacket = new ServerHandshakePacket()
        {
            SourceConnectionId = _serverConnectionId,
            DestinationConnectionId = clientInitialPacket.SourceConnectionId,
            Raw = ArrayPoolManager.Shared.Rent(QuicListener.MaxUpdMessageSize),
        };

        _quicPacketWriter.SendHandshake(handshakePacket, cryptoResponse.HandshakeCryptoFrame, cryptoResponse.TlsTrafficSecret, _clientAddress);
        cryptoResponse.HandshakeCryptoFrame.Dispose();

        payload = payload[(consumedOffset + consumedLength + (int)length)..];

    }

    private TlsResult? ProcessCryptoPayload(IReadOnlyCollection<QMemory> data, int length)
    {
        var protocol = new TlsServerProtocol();
        var crypto = new BcTlsCrypto(new SecureRandom());
        var tlsServer = new QuicTlsServer(crypto, _certificate, _serverParameters);
        protocol.Accept(tlsServer);
        var clientHelloHeader = ArrayPool<byte>.Shared.Rent(5);
        clientHelloHeader[0] = 22;
        clientHelloHeader[1] = 0x03;
        clientHelloHeader[2] = 0x04;
        clientHelloHeader[3] = (byte)(length >> 8);
        clientHelloHeader[4] = (byte)(length & 0xFF);
        protocol.OfferInput(clientHelloHeader, 0, 5);
        ArrayPool<byte>.Shared.Return(clientHelloHeader);
        foreach (var item in data)
            protocol.OfferInput(item.Buffer, item.StartIndex, item.Length);        

        if (!TryReadTlsCryptoFrames(protocol, out var frames))
            return null;
        var clientTransportParameters = tlsServer.ClientTransportParameters;
        var tlsTrafficSecret = tlsServer.Context?.SecurityParameters.TrafficSecretServer.Extract() ?? [];
        return (frames.Value.InitialFrame, frames.Value.HandshakeFrame, clientTransportParameters!, tlsTrafficSecret);
    }

    private bool TryReadTlsCryptoFrames(TlsServerProtocol protocol,
        [NotNullWhen(true)] out (PooledArrayOwner InitialFrame, PooledArrayOwner HandshakeFrame)? result)
    {
        result = null;
        int availableBytes = protocol.GetAvailableOutputBytes();
        if (availableBytes <= 9)
            return false;

        var temp = ArrayPool<byte>.Shared.Rent(availableBytes);
        var tempBuffer = temp.AsSpan();
        int actualLength = protocol.ReadOutput(temp, 0, availableBytes);
        Debug.Assert(actualLength == availableBytes);
        Debug.Assert(temp[5] == 0x02); // Server Hello
        var handshakeLength = BinaryPrimitives.ReadInt32BigEndian(tempBuffer[5..]) & 0x00FF_FFFF; // Length is 3 bytes only

        var initalFrame = CreateCryptoFrame(tempBuffer[5..(handshakeLength + 9)], minLength: 1200); // MinLength required to QUIC version
        var cryptoHandshakeFrame = CreateCryptoFrame(tempBuffer[(handshakeLength + 10)..]);
        ArrayPool<byte>.Shared.Return(temp);

        result = (initalFrame, cryptoHandshakeFrame);
        return true;
    }

    private PooledArrayOwner CreateCryptoFrame(ReadOnlySpan<byte> payload, int minLength = 0)
    {
        // CRYPTO Frame {
        //   Type(i) = 0x06,
        //   Offset(i),
        //   Length(i),
        //  Crypto Data(..),
        // }
        var frameHeaderLength = 2 + VariableLenghtIntegerDecoder.GetLength(payload.Length);
        int frameLength = int.Max(minLength, payload.Length + frameHeaderLength);
        var frame = ArrayPoolManager.Shared.Rent(frameLength);
        frame.Span[0] = 6;
        frame.Span[1] = 0;
        VariableLenghtIntegerDecoder.TryWrite(frame.Span[2..], payload.Length, out _);
        payload.CopyTo(frame.Span[frameHeaderLength..]);
        frame.Length = frameLength;
        return frame;
    }

    private PooledArrayOwner CreateAckFrame(ulong packetNumber, int packetsCounts)
    {
        // ACK Frame {
        //   Type(i) = 0x02..0x03,
        //   Largest Acknowledged(i),
        //   ACK Delay(i),
        //   ACK Range Count(i),
        //   First ACK Range(i),
        //   ACK Range(..) ...,
        //   [ECN Counts(..)],
        // }
        var frame = ArrayPoolManager.Shared.Rent(5 * 8);
        var buffer = frame.Span;
        VariableLenghtIntegerDecoder.TryWrite(buffer, 2, out var writtenCount);
        buffer = buffer[writtenCount..];
        VariableLenghtIntegerDecoder.TryWrite(buffer, packetNumber, out writtenCount);
        buffer = buffer[writtenCount..];
        VariableLenghtIntegerDecoder.TryWrite(buffer, 0, out writtenCount);
        buffer = buffer[writtenCount..];
        VariableLenghtIntegerDecoder.TryWrite(buffer, 0, out writtenCount); // ACK Range Count: A variable-length integer specifying the number of ACK Range fields in the frame.
        buffer = buffer[writtenCount..];
        VariableLenghtIntegerDecoder.TryWrite(buffer, packetsCounts, out writtenCount);
        buffer = buffer[writtenCount..];
        frame.Length = frame.Length - buffer.Length;
        return frame;
    }

    private static void ThrowInvalidSourceConnectionIdParameter() =>
        throw new QuicException(ErrorType.TransportParameterError, "Client Transport Parameter InitialSourceConnectionId does not match its Initial Packet Source Connection Id");
}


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
            await _socket.SendToAsync(item.Raw.Memory, item.EndPoint, token);
            item.Raw.Dispose();
        }
    }

    internal void SendHandshake(ServerHandshakePacket handshakePacket, PooledArrayOwner handshakeCryptoFrame, Span<byte> serverTrafficSecret, EndPoint address)
    {
        var serverPacketNumber = _sendingPacketNumberSpace.Handshake++;
        handshakePacket = handshakePacket with { PacketNumber = serverPacketNumber };
        SerializeHandshakePacket(handshakePacket, handshakeCryptoFrame);
        _channel.Writer.TryWrite(new() { Raw = handshakePacket.Raw, EndPoint = address });
    }

    internal void SendInitialPacket(ServerInitialPacket serverInitialPacket, PooledArrayOwner initialCryptoFrame, PooledArrayOwner ackFrame, EndPoint address)
    {
        var serverPacketNumber = _sendingPacketNumberSpace.Initial++;
        serverInitialPacket = serverInitialPacket with { PacketNumber = serverPacketNumber };
        SerializeInitialPacket(serverInitialPacket, initialCryptoFrame, ackFrame);
        _channel.Writer.TryWrite(new() { Raw = serverInitialPacket.Raw, EndPoint = address });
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
    internal static int SerializeInitialPacket(ServerInitialPacket initialPacket, PooledArrayOwner cryptoFrame, PooledArrayOwner ackFrame)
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

        // Length
        var length = packetNumberLength + cryptoFrame.Length + ackFrame.Length + 16; // 16 is the tag length after encoding.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, buffer.Length);
        VariableLenghtIntegerDecoder.TryWrite(buffer, length, out writtenCount);
        buffer = buffer[writtenCount..];
        Span<byte> headerProtectionSampleBase = buffer; // After the length, offset 4 is added later.

        // Prepare server initial secret
        Span<byte> serverInitialSecret = stackalloc byte[32];
        ReadOnlySpan<byte> serverInLabel = [0x00, 0x20, 0x0f, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x73, 0x65, 0x72, 0x76, 0x65, 0x72, 0x20, 0x69, 0x6e, 0x00];
        QuicProtection.CalculateHeaderProtectionMask(initialPacket.DestinationConnectionId, serverInLabel, serverInitialSecret);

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
        Span<byte> packetPayload = buffer.Slice(0, cryptoFrame.Length + ackFrame.Length);
        using var aesgcm = new AesGcm(packetKey, tagSizeInBytes: 16);
        aesgcm.Encrypt(nonce, packetPayload,
            buffer[..(cryptoFrame.Length + ackFrame.Length)],
            tag: buffer.Slice(cryptoFrame.Length + ackFrame.Length, 16),
            associatedData: destination[..(destination.Length - buffer.Length)]);
        buffer = buffer[(cryptoFrame.Length + ackFrame.Length + 16)..]; // Tag size is 16 bytes.

        // Apply Header Protection
        Span<byte> mask = stackalloc byte[16];
        QuicProtection.GenerateAesHpMask(serverInitialSecret, headerProtectionSampleBase[4..20], mask);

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
    /// <param name="cryptoFrame"></param>
    /// <returns>The length of the serialized packet.</returns>
    private static int SerializeHandshakePacket(ServerHandshakePacket serverHandshakePacket, PooledArrayOwner cryptoFrame)
    {
        // Max Longer header size 59 
        var destination = serverHandshakePacket.Raw.Span;
        var buffer = destination;
        Debug.Assert(buffer.Length > 59 + cryptoFrame.Length);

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

        // Token Length must be zero when sent by the server
        buffer[0] = 0;
        buffer = buffer[1..];

        // Length
        var length = packetNumberLength + cryptoFrame.Length + 16; // 16 is the tag length after encoding.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, buffer.Length);
        VariableLenghtIntegerDecoder.TryWrite(buffer, length, out writtenCount);
        buffer = buffer[writtenCount..];
        Span<byte> headerProtectionSampleBase = buffer; // After the length, offset 4 is added later.

        // Prepare server initial secret
        Span<byte> serverInitialSecret = stackalloc byte[32];
        ReadOnlySpan<byte> serverInLabel = [0x00, 0x20, 0x0f, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x73, 0x65, 0x72, 0x76, 0x65, 0x72, 0x20, 0x69, 0x6e, 0x00];
        QuicProtection.CalculateHeaderProtectionMask(serverHandshakePacket.DestinationConnectionId, serverInLabel, serverInitialSecret);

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
        Span<byte> packetPayload = buffer.Slice(0, cryptoFrame.Length);
        using var aesgcm = new AesGcm(packetKey, tagSizeInBytes: 16);
        aesgcm.Encrypt(nonce, packetPayload,
            buffer[..(cryptoFrame.Length)],
            tag: buffer.Slice(cryptoFrame.Length, 16),
            associatedData: destination[..(destination.Length - buffer.Length)]);
        buffer = buffer[(cryptoFrame.Length + 16)..]; // Tag size is 16 bytes.

        // Apply Header Protection
        Span<byte> mask = stackalloc byte[16];
        QuicProtection.GenerateAesHpMask(serverInitialSecret, headerProtectionSampleBase[4..20], mask);

        // Protect the packet number and the packet number length.
        destination[0] ^= (byte)(mask[0] & 0x0F);
        for (int i = 0; i < packetNumberLength; i++)
            packetNumberSerialized[i] ^= mask[i + 1];

        serverHandshakePacket.Raw.Length = destination.Length - buffer.Length;
        return serverHandshakePacket.Raw.Length;
    }
}

internal sealed class CryptoOffsetBuffer
{
    private int _currentOffset = 0;

    private readonly Dictionary<int, QMemory> _buffer = new();

    internal (IReadOnlyCollection<QMemory> Data, int Length) Append(int offset, QMemory data)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(offset, _currentOffset);
        if (_currentOffset != offset)
        {
            _buffer.TryAdd(offset, data);
            return ([], 0);
        }

        _currentOffset += data.Length;
        return ([data], data.Length);

        List<QMemory> segments = [];
        int totalLength = 0;
        while (_buffer.TryGetValue(_currentOffset, out var segment))
        {
            _currentOffset += segment.Length;
            segments.Add(segment);
            totalLength += segment.Length;
            _buffer.Remove(_currentOffset);
        }
        return (segments, totalLength);
    }
}