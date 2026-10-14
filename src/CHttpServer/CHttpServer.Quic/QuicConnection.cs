using System.Buffers;
using System.Buffers.Binary;
using System.Collections;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Org.BouncyCastle.Asn1.Misc;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Ocsp;
using Org.BouncyCastle.Pqc.Crypto.Lms;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using Org.BouncyCastle.Utilities;
using static System.Runtime.InteropServices.JavaScript.JSType;
using static CHttpServer.Quic.ArrayPoolManager;

namespace CHttpServer.Quic;

internal readonly struct ConnectionId(string ConnectionId, long SequenceNumber);

internal ref struct InitialPacket
{
    public required bool IsParsed { get; init; }
    public required bool IsCompleted { get; init; }
    public required ulong PacketNumber { get; init; }
    public ReadOnlyMemory<byte> DestinationConnectionId { get; init; }
    public ReadOnlyMemory<byte> SourceConnectionId { get; init; }
    public int PayloadOffset { get; set; }
    public int PayloadLength { get; set; }
    public required ArrayOwner Raw { get; init; }
}

internal ref struct HandshakePacket
{
    public ulong PacketNumber { get; init; }
    public ReadOnlyMemory<byte> DestinationConnectionId { get; init; }
    public ReadOnlyMemory<byte> SourceConnectionId { get; init; }
    public int PayloadOffset { get; set; }
    public int PayloadLength { get; set; }
    public ArrayOwner Raw { get; init; }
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
    private PacketNumberSpaces _sendingPacketNumberSpace = new();
    private readonly TransportParameters _serverParameters;
    private TransportParameters? _clientParameters;
    private readonly byte[] _serverConnectionId;
    private byte[]? _clientConnectionId;
    private readonly ArrayPoolManager _arrayPoolManager;
    private readonly QuicPacketWriter _quicPacketWriter;
    private readonly X509Certificate2 _certificate;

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
        _arrayPoolManager = memoryPool ?? ArrayPoolManager.Shared;
        _quicPacketWriter = quicPacketWriter;
        _certificate = certificate;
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

    internal static QuicConnection? CreateFromInitialPacket(ArrayOwner packet, SocketReceiveFromResult receiveFromResult, QuicPacketWriter quicPacketWriter, X509Certificate2 certificate, ArrayPoolManager? memoryPool = null)
    {
        var payload = ParseClientInitialPacket(packet);
        var connection = new QuicConnection(receiveFromResult, quicPacketWriter, certificate, memoryPool);
        connection.ProcessFrames(payload);
        payload.Raw.Dispose();
        return connection;
    }

    internal static InitialPacket ParseClientInitialPacket(ArrayOwner packet)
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
    internal static InitialPacket ParseInitialPacket(ArrayOwner packet, ReadOnlySpan<byte> clientInLabel)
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
        CalculateHeaderProtectionMask(dcid, clientInLabel, clientInitialSecret);
        GenerateAesHpMask(clientInitialSecret, headerProtectionSample, mask);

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
        GetPacketProtectionIV(clientInitialSecret, packetKey, ivPacketProtection);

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

    private static void CalculateHeaderProtectionMask(
        ReadOnlyMemory<byte> dcid,
        ReadOnlySpan<byte> label,
        Span<byte> clientServerInitialSecret)
    {
        // Header protection removed
        ReadOnlySpan<byte> salt = [0x38, 0x76, 0x2c, 0xf7, 0xf5, 0x59, 0x34, 0xb3, 0x4d, 0x17, 0x9a, 0xe6, 0xa4, 0xc8, 0x0c, 0xad, 0xcc, 0xbb, 0x7f, 0x0a];
        Span<byte> initialSecret = stackalloc byte[32];
        int prkLength = HKDF.Extract(HashAlgorithmName.SHA256, dcid.Span, salt, initialSecret);

        HKDF.Expand(HashAlgorithmName.SHA256, initialSecret, clientServerInitialSecret, label);
    }

    private static void GetPacketProtectionIV(ReadOnlySpan<byte> clientServerInitialSecret, Span<byte> packetKey, Span<byte> ivPacketProtection)
    {
        ReadOnlySpan<byte> quicKeyLabel = [0x00, 0x10, 0x0e, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x71, 0x75, 0x69, 0x63, 0x20, 0x6b, 0x65, 0x79, 0x00];
        HKDF.Expand(HashAlgorithmName.SHA256, clientServerInitialSecret, packetKey, quicKeyLabel);

        ReadOnlySpan<byte> quicIVLabel = [0x00, 0x0c, 0x0d, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x71, 0x75, 0x69, 0x63, 0x20, 0x69, 0x76, 0x00];
        HKDF.Expand(HashAlgorithmName.SHA256, clientServerInitialSecret, ivPacketProtection, quicIVLabel);
    }

    public static void GenerateAesHpMask(ReadOnlySpan<byte> clientServerInitialSecret, ReadOnlySpan<byte> sample, Span<byte> maskOutput)
    {
        ReadOnlySpan<byte> quicHpLabel = [0x00, 0x10, 0x0d, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x71, 0x75, 0x69, 0x63, 0x20, 0x68, 0x70, 0x00];
        Span<byte> hpKey = stackalloc byte[16];
        HKDF.Expand(HashAlgorithmName.SHA256, clientServerInitialSecret, hpKey, quicHpLabel);

        using var aes = Aes.Create();
        aes.SetKey(hpKey);
        aes.BlockSize = 128;
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        aes.EncryptEcb(sample, maskOutput, PaddingMode.None);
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

        _serverParameters.OriginalDestinationConnectionId = clientInitialPacket.DestinationConnectionId;
        var cryptoResponse = ProcessCryptoPayload(clientInitialPacket,
            cryptoFrameOffset: clientInitialPacket.PayloadOffset + consumedOffset + consumedLength,
            cryptoFrameLength: checked((int)length));
        _clientParameters = cryptoResponse.ClientParameters;

        var serverPacketNumber = _sendingPacketNumberSpace.Initial++;
        InitialPacket serverInitialPacket = new()
        {
            IsParsed = true,
            IsCompleted = true,
            SourceConnectionId = _serverConnectionId,
            DestinationConnectionId = clientInitialPacket.SourceConnectionId,
            Raw = _arrayPoolManager.Rent(QuicListener.MaxUpdMessageSize),
            PacketNumber = serverPacketNumber,
        };

        // TODO Ack frame;
        SerializeInitialPacket(serverInitialPacket, cryptoResponse.InitialCryptoFrame, new(null, []));

        //HandshakePacket handshakePacket = new HandshakePacket()
        //{
        //    Raw = cryptoResponse.HandshakeCryptoFrame,
        //    SourceConnectionId = _serverConnectionId,
        //    DestinationConnectionId = packet.SourceConnectionId,
        //};

        //CreateHandshakePacket( // this method returns list of packets?
        //TODO         SendInitialPacket(), SendHandshakePacket
        payload = payload[(consumedOffset + consumedLength + (int)length)..];
    }

    private (ArrayOwner InitialCryptoFrame, ArrayOwner HandshakeCryptoFrame, TransportParameters ClientParameters)
        ProcessCryptoPayload(InitialPacket clientPacket, int cryptoFrameOffset, int cryptoFrameLength)
    {
        int length = cryptoFrameLength;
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
        protocol.OfferInput(clientPacket.Raw.Buffer, cryptoFrameOffset, cryptoFrameLength);

        var frames = ReadTlsCryptoFrames(protocol);
        var clientTransportParameters = tlsServer.ClientTransportParameters;
        if (clientTransportParameters == null || clientPacket.SourceConnectionId.Span.SequenceEqual(clientTransportParameters.InitialSourceConnectionId))
            ThrowInvalidSourceConnectionIdParameter();
        return (frames.InitialFrame, frames.HandshakeFrame, clientTransportParameters!);
    }

    private (ArrayOwner InitialFrame, ArrayOwner HandshakeFrame) ReadTlsCryptoFrames(TlsServerProtocol protocol)
    {
        int availableBytes = protocol.GetAvailableOutputBytes();
        if (availableBytes <= 0)
            throw new InvalidOperationException();

        var temp = ArrayPool<byte>.Shared.Rent(availableBytes);
        var tempBuffer = temp.AsSpan();
        int actualLength = protocol.ReadOutput(temp, 0, availableBytes);
        Debug.Assert(actualLength == availableBytes);
        Debug.Assert(temp[5] == 0x02); // Server Hello
        var handshakeLength = BinaryPrimitives.ReadInt32BigEndian(tempBuffer[5..]) & 0x00FF_FFFF; // Length is 3 bytes only

        var initalFrame = CreateCryptoFrame(tempBuffer[5..(handshakeLength + 9)], minLength: 1200); // MinLength required to QUIC version
        var cryptoHandshakeFrame = CreateCryptoFrame(tempBuffer[(handshakeLength + 10)..]);
        ArrayPool<byte>.Shared.Return(temp);

        return (initalFrame, cryptoHandshakeFrame);
    }

    private ArrayOwner CreateCryptoFrame(ReadOnlySpan<byte> payload, int minLength = 0)
    {
        // CRYPTO Frame {
        //   Type(i) = 0x06,
        //   Offset(i),
        //   Length(i),
        //  Crypto Data(..),
        // }
        var frameHeaderLength = 2 + VariableLenghtIntegerDecoder.GetLength(payload.Length);
        int frameLength = int.Max(minLength, payload.Length + frameHeaderLength);
        var frame = _arrayPoolManager.Rent(frameLength);
        frame.Span[0] = 6;
        frame.Span[1] = 0;
        VariableLenghtIntegerDecoder.TryWrite(frame.Span[2..], payload.Length, out _);
        payload.CopyTo(frame.Span[frameHeaderLength..]);
        frame.Length = frameLength;
        return frame;
    }

    /// <summary>
    /// Serialzies an initial packet to the destination.
    /// Handshake Packet {
    ///   Header Form (1) = 1,
    ///   Fixed Bit(1) = 1,
    ///   Long Packet Type(2) = 10,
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
    internal int SerializeInitialPacket(InitialPacket initialPacket, ArrayOwner cryptoFrame, ArrayOwner ackFrame)
    {
        // Max Longer header size 47 
        var destination = initialPacket.Raw.Span;
        var buffer = destination;
        Debug.Assert(buffer.Length > 47 + cryptoFrame.Length + ackFrame.Length);

        // PacketNumberLength is always 1, hence one less value.
        var packetNumber = initialPacket.PacketNumber;
        var packetNumberLength = VariableLenghtIntegerDecoder.GetLength(packetNumber);
        Debug.Assert(packetNumberLength == 1);
        buffer[0] = 0b1110_0000; // PacketNumberLength-1 is hardcoded here.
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
        CalculateHeaderProtectionMask(initialPacket.DestinationConnectionId, serverInLabel, serverInitialSecret);

        // Packet protecion keys
        Span<byte> packetKey = stackalloc byte[16];
        Span<byte> ivPacketProtection = stackalloc byte[12];
        GetPacketProtectionIV(serverInitialSecret, packetKey, ivPacketProtection);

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
        GenerateAesHpMask(serverInitialSecret, headerProtectionSampleBase[4..20], mask);

        // Protect the packet number and the packet number length.
        destination[0] ^= (byte)(mask[0] & 0x0F);
        for (int i = 0; i < packetNumberLength; i++)
            packetNumberSerialized[i] ^= mask[i + 1];

        initialPacket.Raw.Length = destination.Length - buffer.Length;
        return initialPacket.Raw.Length;
    }

    private void CreateHandshakePacket(
        Span<byte> destination,
        ReadOnlyMemory<byte> dcid,
        ReadOnlyMemory<byte> scid,
        ArrayOwner cryptoFrame,
        ArrayOwner ackFrame)
    {
        //Handshake Packet {
        //  Header Form (1) = 1,
        //  Fixed Bit (1) = 1,
        //  Long Packet Type (2) = 2,
        //  Reserved Bits (2),
        //  Packet Number Length (2),
        //  Version (32),
        //  Destination Connection ID Length (8),
        //  Destination Connection ID (0..160),
        //  Source Connection ID Length (8),
        //  Source Connection ID (0..160),
        //  Length (i),
        //  Packet Number (8..32),
        //  Packet Payload (8..),
        //}

        // Max Longer header size 47 
        var buffer = destination;
        Debug.Assert(buffer.Length > 47 + cryptoFrame.Length + ackFrame.Length);

        // PacketNumberLength is always 1, hence one less value.
        buffer[0] = 0b1110_0000;
        buffer = buffer[1..];

        // Version: one.
        BinaryPrimitives.WriteUInt32BigEndian(buffer, 1);
        buffer = buffer[4..];

        // Destination Connection Id (Length and value)
        VariableLenghtIntegerDecoder.TryWrite(buffer, dcid.Length, out var writtenCount);
        Debug.Assert(writtenCount == 1);
        buffer = buffer[1..];
        dcid.Span.CopyTo(buffer);
        buffer = buffer[dcid.Length..];

        // Source Connection Id (Length and value)
        VariableLenghtIntegerDecoder.TryWrite(buffer, scid.Length, out writtenCount);
        Debug.Assert(writtenCount == 1);
        buffer = buffer[1..];
        scid.Span.CopyTo(buffer);
        buffer = buffer[scid.Length..];

        // Length
        var packetNumber = _sendingPacketNumberSpace.Handshake;
        _sendingPacketNumberSpace.Handshake++;
        var length = VariableLenghtIntegerDecoder.GetLength(packetNumber) + cryptoFrame.Length + ackFrame.Length;
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, buffer.Length);
        VariableLenghtIntegerDecoder.TryWrite(buffer, length, out writtenCount);
        buffer = buffer[writtenCount..];

        // Packet Number
        VariableLenghtIntegerDecoder.TryWrite(buffer, packetNumber, out writtenCount);
        buffer = buffer[writtenCount..];

        cryptoFrame.Span.CopyTo(buffer);
        buffer = buffer[cryptoFrame.Length..];
        ackFrame.Span.CopyTo(buffer);
        buffer = buffer[ackFrame.Length..];

        //CalculateHeaderProtectionMask(dcid,

        //GetPacketProtectionIV(

        //using var aesgcm = new AesGcm(packetKey, 16);
        //aesgcm.Decrypt(nonce, packetPayload, tag, packetPayload, span[0..(offset + bytesConsumed + packetNumberLength)]);

    }

    private static void ThrowInvalidSourceConnectionIdParameter() =>
        throw new QuicException(ErrorType.TransportParameterError, "Client Transport Parameter InitialSourceConnectionId does not match its Initial Packet Source Connection Id");
}


internal sealed class QuicPacketWriter
{
    private readonly Socket? _socket;

    public QuicPacketWriter()
    {
    }

    public QuicPacketWriter(Socket socket)
    {
        _socket = socket;
    }

    public ValueTask<int> SendHandshake(ArrayOwner crytoFrame, ArrayOwner ackFrame, EndPoint address)
    {
        // todo save to a channel and retrieve in a loop to send
        return _socket?.SendToAsync(crytoFrame.Memory, address) ?? ValueTask.FromResult(0);
    }

    private void WriteLongHeader()
    {
    }
}
