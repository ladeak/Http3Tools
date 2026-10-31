using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CHttpServer.Quic.Crypto;
using CHttpServer.Quic.Data;
using CHttpServer.Quic.Packets;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using TlsResult = (CHttpServer.Quic.Data.PooledArrayOwner InitialCryptoFrame,
    CHttpServer.Quic.Data.PooledArrayOwner HandshakeCryptoFrame,
    CHttpServer.Quic.Data.TransportParameters ClientParameters,
    byte[] TlsTrafficSecret);

namespace CHttpServer.Quic;

internal readonly struct ConnectionId(string ConnectionId, long SequenceNumber);

internal enum ConnectionEstablishmentStatus
{
    Initial,
    Handshake,
    AppicationData
}

public sealed partial class QuicConnection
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
    private ConnectionEstablishmentStatus _connectionEstablishmentStatus;
    private byte[] _tlsTrafficSecret = []; // handshake result

    public byte[] ServerConnectionId => _serverConnectionId;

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
        _connectionEstablishmentStatus = ConnectionEstablishmentStatus.Initial;
    }

    internal TransportParameters? ClientTransportParameter => _clientParameters;

    internal TransportParameters ServerTransportParameter => _serverParameters;

    internal byte[]? OriginalDestinationConnectionId { get; private set; }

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

    internal static QuicConnection? CreateFromInitialPacket(InitialPacket initialPacket, SocketReceiveFromResult receiveFromResult, QuicPacketWriter quicPacketWriter, X509Certificate2 certificate)
    {
        initialPacket = QuicPacketHeaderParser.DecryptInitialPayload(initialPacket);
        var connection = new QuicConnection(receiveFromResult, quicPacketWriter, certificate);
        connection.OriginalDestinationConnectionId = initialPacket.DestinationConnectionId.ToArray();
        connection.ProcessFrames(initialPacket);
        return connection;
    }

    internal void ProcessBurstInitialPacket(InitialPacket initialPacket)
    {
        initialPacket = QuicPacketHeaderParser.DecryptInitialPayload(initialPacket);
        ProcessFrames(initialPacket);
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

    internal void ProcessFrames(InitialPacket packet)
    {
        try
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
                        consumed = ProcessCryptoFrame(payload, packet); break;
                    case 1:
                        consumed = ProcessPingFrame(payload, packet); break;
                    case 0:
                        consumed = ProcessPaddingFrames(payload); break;
                    case 28:
                        consumed = ProcessConnectionCloseFrame(payload, packet); break;
                    default:
                        consumed = 0;
                        Debugger.Break(); break;
                }
                payload = payload[consumed..];
                packet.PayloadOffset += consumed;
            }

            SendAck(packet.SourceConnectionId, packet.PacketNumber);

        }
        catch (Exception ex)
        {
            throw;
        }
    }

    private void SendAck(ReadOnlyMemory<byte> scid, ulong packetNumber)
    {
        //if (_connectionEstablishmentStatus == ConnectionEstablishmentStatus.Handshake)
        //{
        //    ServerHandshakePacket serverPacket = new()
        //    {
        //        SourceConnectionId = _serverConnectionId,
        //        DestinationConnectionId = scid,
        //        Raw = ArrayPoolManager.Shared.Rent(QuicListener.MaxUpdMessageSize),
        //    };
        //    var ackFrame = CreateAckFrame(packetNumber, _receivingPacketNumberSpace.Initial);
        //    _quicPacketWriter.SendHandshake(serverPacket, ackFrame, _tlsTrafficSecret, _clientAddress);
        //}
        //else if (_connectionEstablishmentStatus == ConnectionEstablishmentStatus.Initial)
        //{
        ServerInitialPacket serverInitialPacket = new()
        {
            SourceConnectionId = _serverConnectionId,
            DestinationConnectionId = scid,
            Raw = ArrayPoolManager.Shared.Rent(QuicListener.MaxUpdMessageSize),
            OriginalDestinationConnectionId = OriginalDestinationConnectionId,
        };
        var ackFrame = CreateAckFrame(packetNumber, _receivingPacketNumberSpace.Initial);
        _quicPacketWriter.SendInitialPacket(serverInitialPacket, new(null, []), ackFrame, _clientAddress);
        //}
    }

    private int ProcessConnectionCloseFrame(Span<byte> payload, InitialPacket packet)
    {
        if (!VariableLenghtIntegerDecoder.TryRead(payload, out ulong errorCode, out int consumed))
            throw new InvalidOperationException("Invalid error code");

        if (!VariableLenghtIntegerDecoder.TryRead(payload[consumed..], out ulong frameType, out var consumedBytes))
            throw new InvalidOperationException("Invalid frame type");
        consumed += consumedBytes;
        if (!VariableLenghtIntegerDecoder.TryRead(payload[consumed..], out ulong messageLength, out consumedBytes))
            throw new InvalidOperationException("Invalid message length");
        consumed += consumedBytes;
        var reason = messageLength > 0 ? Encoding.UTF8.GetString(payload.Slice(consumed, (int)messageLength)) : string.Empty;
        throw new QuicException((ErrorType)errorCode, reason);
    }

    private int ProcessPingFrame(ReadOnlySpan<byte> payload, InitialPacket packet)
    {
        CreateAckFrame(packet.PacketNumber, _receivingPacketNumberSpace.Initial);
        return 0;
    }

    private int ProcessPaddingFrames(ReadOnlySpan<byte> payload)
    {
        var firstNonPaddingIndex = payload.IndexOfAnyExcept((byte)0);
        if (firstNonPaddingIndex < 0)
            return payload.Length;
        else
            return firstNonPaddingIndex;

    }

    // CRYPTO Frame {
    //   Type(i) = 0x06,
    //   Offset(i),
    //   Length(i),
    //  Crypto Data(..),
    // }
    private int ProcessCryptoFrame(ReadOnlySpan<byte> payload, InitialPacket clientInitialPacket)
    {
        if (!VariableLenghtIntegerDecoder.TryRead(payload, out ulong offset, out int consumedOffset))
            throw new InvalidOperationException("Invalid offset");

        if (!VariableLenghtIntegerDecoder.TryRead(payload[consumedOffset..], out ulong length, out var consumedLength))
            throw new InvalidOperationException("Invalid length");

        var orderedCryptoFrames = _cryptoOffsetBuffer.Insert(checked((int)offset), new(clientInitialPacket.Raw,
            clientInitialPacket.PayloadOffset + consumedOffset + consumedLength, checked((int)length)));

        _serverParameters.OriginalDestinationConnectionId = clientInitialPacket.DestinationConnectionId;
        var cryptoResult = ProcessCryptoPayload(orderedCryptoFrames.Data, orderedCryptoFrames.TotalLength);
        if (!cryptoResult.HasValue)
        {
            return consumedOffset + consumedLength + (int)length;
        }
        _tlsTrafficSecret = cryptoResult.Value.TlsTrafficSecret;
        var cryptoResponse = cryptoResult.Value;

        if (cryptoResponse.ClientParameters == null || !clientInitialPacket.SourceConnectionId.Span.SequenceEqual(cryptoResponse.ClientParameters.InitialSourceConnectionId))
            ThrowInvalidSourceConnectionIdParameter();
        _clientParameters = cryptoResponse.ClientParameters;

        ServerInitialPacket serverInitialPacket = new()
        {
            SourceConnectionId = _serverConnectionId,
            DestinationConnectionId = clientInitialPacket.SourceConnectionId,
            Raw = ArrayPoolManager.Shared.Rent(QuicListener.MaxUpdMessageSize),
            OriginalDestinationConnectionId = OriginalDestinationConnectionId,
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
        _connectionEstablishmentStatus = ConnectionEstablishmentStatus.Handshake;
        return consumedOffset + consumedLength + (int)length;
    }

    private TlsResult? ProcessCryptoPayload(IReadOnlyCollection<QMemory> data, int length)
    {
        if (length == 0)
            return null;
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
        return (frames.Value.InitialFrame, frames.Value.HandshakeFrame, clientTransportParameters, tlsTrafficSecret);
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

        var clientHelloPart = tempBuffer[5..(handshakeLength + 9)];
        var initalFrame = CreateCryptoFrame(clientHelloPart, 0);
        var cryptoHandshakeFrame = CreateCryptoFrame(tempBuffer[(handshakeLength + 10)..], cryptoStreamOffset: clientHelloPart.Length); // Certificates, EE, etc.
        ArrayPool<byte>.Shared.Return(temp);

        result = (initalFrame, cryptoHandshakeFrame);
        return true;
    }

    private PooledArrayOwner CreateCryptoFrame(ReadOnlySpan<byte> payload, int cryptoStreamOffset)
    {
        // CRYPTO Frame {
        //   Type(i) = 0x06,
        //   Offset(i),
        //   Length(i),
        //  Crypto Data(..),
        // }
        int maxFrameLength = 1 + 8 + 8 + payload.Length;
        var frame = ArrayPoolManager.Shared.Rent(maxFrameLength);
        var buffer = frame.Span;
        buffer[0] = 6;
        VariableLenghtIntegerDecoder.TryWrite(buffer[1..], cryptoStreamOffset, out var writtenCount);
        buffer = buffer[(1 + writtenCount)..];
        VariableLenghtIntegerDecoder.TryWrite(buffer, payload.Length, out writtenCount);
        buffer = buffer[writtenCount..];
        payload.CopyTo(buffer);
        buffer = buffer[payload.Length..];
        frame.Length = frame.Span.Length - buffer.Length;
        return frame;
    }

    private PooledArrayOwner CreateAckFrame(ulong packetNumber, ulong firstAckRange)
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
        VariableLenghtIntegerDecoder.TryWrite(buffer, 50, out writtenCount);
        buffer = buffer[writtenCount..];
        VariableLenghtIntegerDecoder.TryWrite(buffer, 0, out writtenCount); // ACK Range Count: A variable-length integer specifying the number of ACK Range fields in the frame.
        buffer = buffer[writtenCount..];
        VariableLenghtIntegerDecoder.TryWrite(buffer, checked((int)(packetNumber - firstAckRange)), out writtenCount);
        buffer = buffer[writtenCount..];
        frame.Length = frame.Length - buffer.Length;
        return frame;
    }

    private static void ThrowInvalidSourceConnectionIdParameter() =>
        throw new QuicException(ErrorType.TransportParameterError, "Client Transport Parameter InitialSourceConnectionId does not match its Initial Packet Source Connection Id");
}
