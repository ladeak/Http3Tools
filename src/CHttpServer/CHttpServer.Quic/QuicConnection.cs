using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using CHttpServer.Quic.Crypto;
using CHttpServer.Quic.Data;
using CHttpServer.Quic.Packets;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using TlsResult = (CHttpServer.Quic.Data.PooledArrayOwner InitialCryptoFrame,
    CHttpServer.Quic.Data.PooledArrayOwner HandshakeCryptoFrame);

namespace CHttpServer.Quic;

internal struct EncryptionKeys
{
    public byte[] InitialSecret { get; set; }
    public byte[] HandshakeTrafficSecret { get; set; }
    public byte[] AppData { get; set; }
    public TlsCipherSuite CipherSuite { get; set; }
}

public sealed partial class QuicConnection : IDisposable
{
    internal StreamIdCounter StreamIdCounter { get; } = new();

    internal long _nextConnectionId;
    private readonly EndPoint _clientAddress;
    private PacketNumberSpaces _receivingPacketNumberSpace = new();
    private readonly TransportParameters _serverParameters;
    private TransportParameters? _clientParameters;
    private readonly byte[] _serverConnectionId;
    private byte[]? _clientConnectionId;
    private readonly QuicPacketWriter _quicPacketWriter;
    private readonly QuicConnectionSettings _settings;
    private readonly CryptoOffsetBuffer _cryptoOffsetBuffer;
    private readonly CryptoOffsetBuffer _handshakeCryptoOffsetBuffer = new();
    private QuicTlsServer? _tlsServer;
    private QuicTlsServerProtocol? _tlsServerProtocol;
    private EncryptionKeys _serverEncryptionKeys;
    private EncryptionKeys _clientEncryptionKeys;

    public byte[] ServerConnectionId => _serverConnectionId;

    internal QuicConnection(SocketReceiveFromResult receiveFromResult,
        QuicPacketWriter quicPacketWriter,
        QuicConnectionSettings settings,
        ArrayPoolManager? memoryPool = null)
    {
        _clientAddress = receiveFromResult.RemoteEndPoint;
        _serverConnectionId = Guid.NewGuid().ToByteArray();
        _serverParameters = new()
        {
            InitialSourceConnectionId = _serverConnectionId
        };
        _quicPacketWriter = quicPacketWriter;
        _settings = settings;
        _cryptoOffsetBuffer = new();
    }

    internal TransportParameters? ClientTransportParameter => _clientParameters;
    internal TransportParameters ServerTransportParameter => _serverParameters;

    internal byte[]? OriginalDestinationConnectionId { get; private set; }

    internal EncryptionKeys ServerEncryptionKeys => _serverEncryptionKeys;
    internal EncryptionKeys ClientEncryptionKeys => _clientEncryptionKeys;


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

    internal static QuicConnection? CreateFromInitialPacket(InitialPacket initialPacket, SocketReceiveFromResult receiveFromResult, QuicPacketWriter quicPacketWriter, QuicConnectionSettings settings)
    {
        initialPacket = QuicPacketHeaderParser.DecryptInitialPayload(initialPacket);
        var connection = new QuicConnection(receiveFromResult, quicPacketWriter, settings);
        connection.OriginalDestinationConnectionId = initialPacket.DestinationConnectionId.ToArray();
        connection.ProcessFrames(initialPacket);
        return connection;
    }

    internal void ProcessBurstInitialPacket(InitialPacket initialPacket)
    {
        initialPacket = QuicPacketHeaderParser.DecryptInitialPayload(initialPacket);
        ProcessFrames(initialPacket);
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
                    case 2:
                        consumed = ProcessAckFrame(payload); break;
                    case 3:
                        consumed = ProcessAckEcnFrame(payload); break;
                    case 0:
                        consumed = ProcessPaddingFrames(payload); break;
                    case 28:
                        consumed = ProcessConnectionCloseFrame(payload); break;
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

    internal void ProcessHandshakePacket(ClientHandshakePacket packet)
    {
        try
        {
            QuicPacketHeaderParser.DecryptHandshakePayload(packet, ClientEncryptionKeys.HandshakeTrafficSecret, ClientEncryptionKeys.CipherSuite);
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
                    //case 6:
                    //    consumed = ProcessCryptoFrame(payload, packet); break;
                    //case 1:
                    //    consumed = ProcessPingFrame(payload, packet); break;
                    case 2:
                        consumed = ProcessAckFrame(payload); break;
                    case 3:
                        consumed = ProcessAckEcnFrame(payload); break;
                    case 0:
                        consumed = ProcessPaddingFrames(payload); break;
                    case 28:
                        consumed = ProcessConnectionCloseFrame(payload); break;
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

    private int ProcessHandshakeCryptoFrame(ReadOnlySpan<byte> payload, ClientHandshakePacket packet)
    {
        if (!VariableLenghtIntegerDecoder.TryRead(payload, out ulong offset, out int consumedOffset))
            throw new InvalidOperationException("Invalid CRYPTO offset");
        if (!VariableLenghtIntegerDecoder.TryRead(payload[consumedOffset..], out ulong length, out int consumedLength))
            throw new InvalidOperationException("Invalid CRYPTO length");
        if (length > (ulong)(payload.Length - consumedOffset - consumedLength))
            throw new InvalidOperationException("Truncated CRYPTO frame");

        var orderedFrames = _handshakeCryptoOffsetBuffer.Insert(checked((int)offset), new(packet.Raw,
            packet.PayloadOffset + consumedOffset + consumedLength, checked((int)length)));
        if (orderedFrames.TotalLength > 0)
            ProcessCryptoPayload(orderedFrames.Data, orderedFrames.TotalLength);

        return consumedOffset + consumedLength + checked((int)length);
    }



    private void SendAck(ReadOnlyMemory<byte> scid, ulong packetNumber)
    {
        ServerInitialPacket serverInitialPacket = new()
        {
            SourceConnectionId = _serverConnectionId,
            DestinationConnectionId = scid,
            Raw = ArrayPoolManager.Shared.Rent(QuicListener.MaxUpdMessageSize),
            OriginalDestinationConnectionId = OriginalDestinationConnectionId,
        };
        var ackFrame = CreateAckFrame(packetNumber, _receivingPacketNumberSpace.Initial);
        _quicPacketWriter.SendInitialPacket(serverInitialPacket, new(null, []), ackFrame, _clientAddress);
    }

    private int ProcessConnectionCloseFrame(Span<byte> payload)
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

    private static int ProcessAckFrame(ReadOnlySpan<byte> payload)
    {
        int consumed = 0;
        bool parseResult = VariableLenghtIntegerDecoder.TryRead(payload, out ulong largestAcked, out int bytesRead);
        consumed += bytesRead;
        parseResult &= VariableLenghtIntegerDecoder.TryRead(payload[consumed..], out ulong ackDelay, out bytesRead);
        consumed += bytesRead;
        parseResult &= VariableLenghtIntegerDecoder.TryRead(payload[consumed..], out ulong ackRangeCount, out bytesRead);
        consumed += bytesRead;
        parseResult &= VariableLenghtIntegerDecoder.TryRead(payload[consumed..], out ulong firstAckRange, out bytesRead);
        consumed += bytesRead;

        for (ulong i = 0; i < ackRangeCount; i++)
        {
            parseResult &= VariableLenghtIntegerDecoder.TryRead(payload[consumed..], out ulong gap, out bytesRead);
            consumed += bytesRead;
            parseResult &= VariableLenghtIntegerDecoder.TryRead(payload[consumed..], out ulong ackRangeLength, out bytesRead);
            consumed += bytesRead;
        }
        if (!parseResult)
            ThrowFrameEncodingError();

        // TODO: handle range.

        return consumed;
    }

    private static int ProcessAckEcnFrame(ReadOnlySpan<byte> payload)
    {
        int consumed = ProcessAckFrame(payload);

        // ECN parts only consumed.
        bool parseResult = VariableLenghtIntegerDecoder.TryRead(payload[consumed..], out _, out var bytesRead);
        consumed += bytesRead;
        parseResult &= VariableLenghtIntegerDecoder.TryRead(payload[consumed..], out _, out bytesRead);
        consumed += bytesRead;
        parseResult &= VariableLenghtIntegerDecoder.TryRead(payload[consumed..], out _, out bytesRead);
        consumed += bytesRead;

        if (!parseResult)
            ThrowFrameEncodingError();

        return consumed;
    }

    private static void ThrowFrameEncodingError() => throw new QuicException(ErrorType.FrameEncodingError);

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

        _serverParameters.OriginalDestinationConnectionId = OriginalDestinationConnectionId
            ?? throw new InvalidOperationException("Connection is missing its original destination connection ID");
        var cryptoResult = ProcessCryptoPayload(orderedCryptoFrames.Data, orderedCryptoFrames.TotalLength);
        if (!cryptoResult.HasValue)
        {
            return consumedOffset + consumedLength + (int)length;
        }
        var cryptoResponse = cryptoResult.Value;

        if (_clientParameters == null || !clientInitialPacket.SourceConnectionId.Span.SequenceEqual(_clientParameters.InitialSourceConnectionId))
            ThrowInvalidSourceConnectionIdParameter();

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

        _quicPacketWriter.SendHandshake(handshakePacket, cryptoResponse.HandshakeCryptoFrame, ServerEncryptionKeys.HandshakeTrafficSecret, _clientAddress);
        cryptoResponse.HandshakeCryptoFrame.Dispose();
        return consumedOffset + consumedLength + (int)length;
    }

    private TlsResult? ProcessCryptoPayload(IReadOnlyCollection<QMemory> data, int length)
    {
        if (length == 0)
            return null;

        if (_tlsServerProtocol is null)
        {
            var crypto = new BcTlsCrypto(new SecureRandom());
            _tlsServer = new QuicTlsServer(crypto, _settings.Certificate, _serverParameters);
            _tlsServerProtocol = new QuicTlsServerProtocol();
            _tlsServerProtocol.Accept(_tlsServer);
        }

        foreach (var item in data)
            _tlsServerProtocol.OfferHandshakeInput(item.Buffer, item.StartIndex, item.Length);

        var output = _tlsServerProtocol.TakeHandshakeData();
        if (output.Initial.Length == 0 && output.Handshake.Length == 0)
            return null;
        if (output.Application.Length != 0)
            throw new InvalidOperationException("Application level TLS messages cannot be emitted in response to a ClientHello.");

        if (output.Handshake.Length != 0 && _tlsServerProtocol.ServerHandshakeTrafficSecret.Length == 0)
            throw new InvalidOperationException("The TLS server did not provide its handshake traffic secret.");

        var initialCryptoFrame = CreateCryptoFrame(output.Initial.Span, cryptoStreamOffset: 0);
        var handshakeCryptoFrame = CreateCryptoFrame(output.Handshake.Span, cryptoStreamOffset: 0);
        Debug.Assert(_tlsServer != null);
        _clientParameters = _tlsServer.ClientTransportParameters;
        _serverEncryptionKeys.HandshakeTrafficSecret = _tlsServerProtocol.ServerHandshakeTrafficSecret;
        _clientEncryptionKeys.HandshakeTrafficSecret = _tlsServerProtocol.ClientHandshakeTrafficSecret;
        _clientEncryptionKeys.CipherSuite = _tlsServerProtocol.CypherSuite;
        _serverEncryptionKeys.CipherSuite = _tlsServerProtocol.CypherSuite;
        _tlsServerProtocol.Clear();
        return (initialCryptoFrame, handshakeCryptoFrame);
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

    public void Dispose()
    {
        _tlsServerProtocol?.Dispose();
    }
}
