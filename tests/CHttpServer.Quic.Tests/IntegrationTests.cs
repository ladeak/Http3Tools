using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Quic;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CHttpServer.Quic.Data;
using CHttpServer.Quic.Packets;
using Xunit;

namespace CHttpServer.Quic.Tests;

[SupportedOSPlatform("windows")]
[SupportedOSPlatform("linux")]
public class IntegrationTests
{
    [Fact]
    public async Task InitializePacketAsClient()
    {
        CancellationTokenSource stop = new();
        var quicServer = new CHttpServer.Quic.QuicListener(new() { Endpoint = new IPEndPoint(IPAddress.Any, 5701), Backlog = 100 });
        var listening = Task.Run(() => quicServer.ListenAsync(stop.Token));
        await Task.Delay(1000);
        var clientConnection = await System.Net.Quic.QuicConnection.ConnectAsync(new QuicClientConnectionOptions()
        {
            RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 5701),
            DefaultCloseErrorCode = 0x0100,
            DefaultStreamErrorCode = 0x010C,
            MaxInboundUnidirectionalStreams = 1,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions() { RemoteCertificateValidationCallback = (_, _, _, _) => true, ApplicationProtocols = [new SslApplicationProtocol("h3"u8.ToArray())] },
            IdleTimeout = Debugger.IsAttached ? TimeSpan.MaxValue : TimeSpan.Zero,
            MaxInboundBidirectionalStreams = 10,
            HandshakeTimeout = Debugger.IsAttached ? TimeSpan.FromMinutes(5) : TimeSpan.Zero,
        }, TestContext.Current.CancellationToken);

        stop.CancelAfter(30_000);
        await listening;
    }

    [Fact]
    public async Task InitializePacketAsServer()
    {
        CancellationTokenSource stop = new();
        var serverConnectionOptions = new QuicServerConnectionOptions
        {
            DefaultStreamErrorCode = 0x010C,
            DefaultCloseErrorCode = 0x0100,
            ServerAuthenticationOptions = new SslServerAuthenticationOptions
            {
                ServerCertificate = X509CertificateLoader.LoadPkcs12FromFile("testCert.pfx", "testPassword", X509KeyStorageFlags.Exportable),
                ApplicationProtocols = [new SslApplicationProtocol("h3"u8.ToArray())],
                EnabledSslProtocols = SslProtocols.Tls13
            }
        };
        var server = await System.Net.Quic.QuicListener.ListenAsync(new QuicListenerOptions()
        {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 5701),
            ListenBacklog = 512,
            ApplicationProtocols = [new SslApplicationProtocol("h3"u8.ToArray())],
            ConnectionOptionsCallback = (_, _, _) => ValueTask.FromResult(serverConnectionOptions)
        }, TestContext.Current.CancellationToken);

        Socket clientSocket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        clientSocket.Bind(new IPEndPoint(IPAddress.Loopback, 5702));
        var received = new byte[QuicListener.MaxUpdMessageSize];
        var p1 = clientSocket.ReceiveFromAsync(received, new IPEndPoint(IPAddress.Loopback, 5701));

        var packet = new ServerInitialPacket()
        {
            Raw = new(null, new byte[1500]),
            DestinationConnectionId = new byte[] { 0x17, 0x02, 0xc4, 0x1f, 0x8f, 0x5f, 0x3c, 0x2f },
            SourceConnectionId = new byte[] { },
            PacketNumber = 0x01,
            OriginalDestinationConnectionId = new byte[] { 0x17, 0x02, 0xc4, 0x1f, 0x8f, 0x5f, 0x3c, 0x2f },
        };
        ReadOnlySpan<byte> clientInLabel = [0x00, 0x20, 0x0f, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x63, 0x6c, 0x69, 0x65, 0x6e, 0x74, 0x20, 0x69, 0x6e, 0x00];
        var cryptoFrame = new byte[] { 0x06,0x00,0x41,0xa2,0x01,0x00,0x01,0x9e,0x03,0x03,0x3d,0x3c,0x58,0xcd,0x51,0x05,0xbc,0x7c,0x56,0x05,0xa5,0x1a,0x4d,0x03,0x73,0x55,0xac,
0x9c,0xeb,0xfa,0x38,0x86,0xbb,0x92,0x1b,0x0a,0xfa,0x34,0x2e,0x74,0xe0,0x01,0x00,0x00,0x04,0x13,0x02,0x13,0x01,0x01,0x00,0x01,
0x71,0x00,0x2b,0x00,0x03,0x02,0x03,0x04,0x00,0x0d,0x00,0x1a,0x00,0x18,0x08,0x04,0x08,0x05,0x08,0x06,0x04,0x01,0x05,0x01,0x02,
0x01,0x04,0x03,0x05,0x03,0x02,0x03,0x02,0x02,0x06,0x01,0x06,0x03,0x00,0x23,0x00,0x00,0x00,0x0a,0x00,0x08,0x00,0x06,0x00,0x1d,
0x00,0x17,0x00,0x18,0x00,0x0b,0x00,0x02,0x01,0x00,0x00,0x10,0x00,0x05,0x00,0x03,0x02,0x68,0x33,0x00,0x33,0x00,0xd0,0x00,0xce,
0x00,0x1d,0x00,0x20,0xc5,0x90,0xa6,0x91,0x2a,0x72,0x28,0xd2,0x8a,0x68,0xf9,0x83,0xe1,0xf1,0x25,0xc0,0x64,0x25,0x1c,0x99,0x41,
0x03,0x30,0xc6,0xd7,0x43,0xcc,0x67,0x18,0x54,0x28,0x1c,0x00,0x17,0x00,0x41,0x04,0x8a,0xda,0xfc,0xb7,0xdc,0xd5,0x82,0x3c,0x9d,
0x3e,0x27,0x9d,0xf6,0xb9,0x3b,0xc9,0x65,0x24,0xed,0x9e,0xbd,0xd5,0xbe,0x11,0x57,0xa5,0xd1,0x53,0x5d,0x11,0x73,0x22,0x0b,0x43,
0x9f,0x34,0x86,0x84,0x7f,0x2f,0xe7,0x65,0x80,0x61,0x87,0xac,0xf9,0x16,0xe3,0xe9,0xba,0x24,0x16,0xef,0x17,0x17,0x00,0x30,0x95,
0x81,0xeb,0x9a,0xed,0x01,0x00,0x18,0x00,0x61,0x04,0xe4,0xb4,0x47,0x6f,0x62,0x93,0x3f,0x68,0x5c,0xea,0x5f,0x3f,0xa6,0x78,0x10,
0xd8,0xc2,0x7f,0x44,0x76,0x8e,0xd0,0x37,0x8e,0x52,0xc4,0x0e,0xd8,0x53,0x9a,0xf1,0xdd,0xfe,0xb4,0x8d,0x47,0x3e,0x96,0xfc,0x25,
0x8a,0x15,0x4e,0xaf,0x71,0x51,0xb6,0x40,0x9f,0x5c,0x21,0x55,0xd6,0x46,0xa1,0xfa,0x5b,0x91,0x97,0x09,0xef,0xf8,0xfc,0x5e,0xdb,
0x11,0xff,0xa0,0xcb,0x55,0xa4,0x19,0x80,0xf5,0x3f,0xce,0x61,0x7b,0xc4,0x10,0x69,0x0e,0xab,0xaa,0x6f,0x82,0x9a,0x85,0xba,0x20,
0x5b,0xb0,0xb6,0xd7,0x9c,0x0d,0x00,0x31,0x00,0x00,0x00,0x17,0x00,0x00,0xff,0x01,0x00,0x01,0x00,0x00,0x39,0x00,0x42,0x01,0x08,
0xc0,0x03,0x46,0xdc,0x5d,0x63,0x88,0x65,0x03,0x02,0x45,0xc0,0x04,0x04,0x81,0x00,0x00,0x00,0x05,0x04,0x80,0x01,0x00,0x00,0x06,
0x04,0x80,0x01,0x00,0x00,0x07,0x04,0x80,0x01,0x00,0x00,0x08,0x01,0x0a,0x09,0x01,0x01,0x0a,0x01,0x08,0x0b,0x01,0x29,0x0e,0x01,
0x04,0x0f,0x00,0xc0,0x00,0x00,0x00,0xff,0x04,0xde,0x1b,0x02,0x7e,0x80,0x00,0x2d,0x00,0x02,0x01,0x01,0x00,0x00
};
        var length = QuicPacketWriter.SerializeInitialPacket(packet, new PooledArrayOwner(null, cryptoFrame), new PooledArrayOwner(null, []), clientInLabel);

        await clientSocket.SendToAsync(packet.Raw.Memory[..length], SocketFlags.None, new IPEndPoint(IPAddress.Loopback, 5701));

        var p11 = await p1;
        ReadOnlySpan<byte> serverInLabel = [0x00, 0x20, 0x0f, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x73, 0x65, 0x72, 0x76, 0x65, 0x72, 0x20, 0x69, 0x6e, 0x00];
        var r = ParseInitialPacket(new(received, 0, p11.ReceivedBytes), serverInLabel, new byte[] { 0x17, 0x02, 0xc4, 0x1f, 0x8f, 0x5f, 0x3c, 0x2f });
        ProcessFrames(r);

        var p2 = await clientSocket.ReceiveFromAsync(received, new IPEndPoint(IPAddress.Loopback, 5701));
        ReadOnlySpan<byte> serverInLabel2 = [0x00, 0x20, 0x0f, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x73, 0x65, 0x72, 0x76, 0x65, 0x72, 0x20, 0x69, 0x6e, 0x00];
        r = ParseHandshakePacket(new(received, 0, p11.ReceivedBytes), serverInLabel2, new byte[] { 0x17, 0x02, 0xc4, 0x1f, 0x8f, 0x5f, 0x3c, 0x2f });
        ProcessFrames(r);

        stop.CancelAfter(30_000);
        await server.DisposeAsync();
    }

    [Fact]
    public async Task ManualTest()
    {
        CancellationTokenSource stop = new();
        var quicServer = new CHttpServer.Quic.QuicListener(new() { Endpoint = new IPEndPoint(IPAddress.Any, 7297), Backlog = 1 });
        var listening = Task.Run(() => quicServer.ListenAsync(stop.Token));
        stop.CancelAfter(60_000);
        await listening;

        //msedge --user-data-dir=/tmp/chrome-profile --origin-to-force-quic-on=127.0.0.1:7297 --ignore-certificate-errors-spki-list=5QveYGg8xaCnnZWvkC9Y6v9lQVmF2BCozvds6Cn6F6k= https://127.0.0.1:7297
    }

    [Fact]
    public async Task Rfc9001Sample_WithSocket()
    {
        CancellationTokenSource cts = new();
        var quicServer = new CHttpServer.Quic.QuicListener(new() { Endpoint = new IPEndPoint(IPAddress.Any, 7297), Backlog = 1 });
        var server = quicServer.ListenAsync(cts.Token);
        Socket clientSocket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        clientSocket.Bind(new IPEndPoint(IPAddress.Any, 7298));
        var received = new byte[QuicListener.MaxUpdMessageSize];
        await clientSocket.SendToAsync(InitializationTests.SampleInput, SocketFlags.None, new IPEndPoint(IPAddress.Loopback, 7297));

        var message1Length = await clientSocket.ReceiveAsync(received, SocketFlags.None);
        Assert.Equal(12, received.AsSpan(0, message1Length)[0] >> 4); // Initial packet

        var message2Length = await clientSocket.ReceiveAsync(received, SocketFlags.None);
        Assert.Equal(14, received.AsSpan(0, message1Length)[0] >> 4); // Handshake packet

        cts.Cancel();
        await server;
    }

    internal static InitialPacket ParseInitialPacket(QMemory packet, ReadOnlySpan<byte> label, ReadOnlySpan<byte> originalDcid)
    {
        // Initial packet's datagram size must be at least 1200 bytes.
        var buffer = packet.Span;
        if (buffer.Length < 1200)
            return new InitialPacket() { Raw = packet };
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
        QuicProtection.CalculateHeaderProtectionMask(originalDcid, label, clientInitialSecret);
        QuicProtection.GenerateAesHpMask(clientInitialSecret, headerProtectionSample, mask);

        var unmaskedmaskHeader = mask[0] ^ buffer[0];

        // Write the unmasked value back
        buffer[0] = (byte)((buffer[0] & 0xF0) | (unmaskedmaskHeader & 0x0F));

        //int reservedBits = (unmaskedmaskHeader & 0b000_1100) >> 2;
        int packetNumberLength = (unmaskedmaskHeader & 0b000_0011) + 1;

        // Packet number decoding: 1-4 bytes.
        for (int i = 0; i < packetNumberLength; i++)
            buffer[offset + packetLengthLength + i] = (byte)(buffer[offset + packetLengthLength + i] ^ mask[i + 1]);
        ReadOnlySpan<byte> packetNumber = buffer.Slice(offset + packetLengthLength, packetNumberLength);

        // Packet protection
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
            DestinationConnectionId = dcid,
            SourceConnectionId = scid,
            PacketNumberRaw = packetNumber,
            PayloadOffset = packetPayloadStart,
            PayloadLength = packetPayloadLength,
            Raw = packet
        };
    }

    private static byte[] _tlsSecret;
    internal static void ProcessFrames(InitialPacket packet)
    {
        try
        {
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
                        consumed = 0;
                        VariableLenghtIntegerDecoder.TryRead(payload, out ulong offset, out var c);
                        consumed += c;
                        VariableLenghtIntegerDecoder.TryRead(payload[consumed..], out ulong length, out c);
                        consumed += c + (int)length;
                        break;
                    case 1:
                        consumed = 0; break;
                    case 0:
                        consumed = 0; break;
                    case 28:
                        consumed = 0;
                        VariableLenghtIntegerDecoder.TryRead(payload, out ulong errorCode, out c);
                        consumed += c;
                        VariableLenghtIntegerDecoder.TryRead(payload[consumed..], out ulong ft, out c);
                        consumed += c;
                        VariableLenghtIntegerDecoder.TryRead(payload[consumed..], out ulong ml, out c);
                        consumed += c;
                        var reason = Encoding.UTF8.GetString(payload.Slice(consumed, (int)ml));
                        break;
                    case 2:
                        consumed = 0;
                        VariableLenghtIntegerDecoder.TryRead(payload, out ulong la, out c);
                        consumed += c;
                        VariableLenghtIntegerDecoder.TryRead(payload[consumed..], out ulong ackDelay, out c);
                        consumed += c;
                        VariableLenghtIntegerDecoder.TryRead(payload[consumed..], out ulong ackRangeCount, out c);
                        consumed += c;
                        VariableLenghtIntegerDecoder.TryRead(payload[consumed..], out ulong firstAckRange, out c);
                        consumed += c;
                        for (int i = 0; i < (int)ackRangeCount; i++)
                        {
                            VariableLenghtIntegerDecoder.TryRead(payload[consumed..], out ulong gab, out c);
                            consumed += c;
                            VariableLenghtIntegerDecoder.TryRead(payload[consumed..], out ulong ackRangeLength, out c);
                            consumed += c;
                        }

                        break;
                    default:
                        consumed = 0;
                        Debugger.Break(); break;
                }
                payload = payload[consumed..];
                packet.PayloadOffset += consumed;
            }
        }
        catch (Exception ex)
        {
            throw;
        }
    }

    //private static byte[] ProcessCryptoPayload(ReadOnlyMemory<byte> payload)
    //{
    //    var protocol = new TlsServerProtocol();
    //    var crypto = new BcTlsCrypto(new SecureRandom());
    //    var tlsServer = new QuicTlsServer(crypto, X509CertificateLoader.LoadPkcs12FromFile("testCert.pfx", "testPassword", X509KeyStorageFlags.Exportable), new TransportParameters());
    //    protocol.Accept(tlsServer);
    //    var clientHelloHeader = ArrayPool<byte>.Shared.Rent(5);
    //    clientHelloHeader[0] = 22;
    //    clientHelloHeader[1] = 0x03;
    //    clientHelloHeader[2] = 0x04;
    //    clientHelloHeader[3] = (byte)(payload.Length >> 8);
    //    clientHelloHeader[4] = (byte)(payload.Length & 0xFF);
    //    protocol.OfferInput(clientHelloHeader, 0, 5);
    //    ArrayPool<byte>.Shared.Return(clientHelloHeader);

    //    protocol.OfferInput(payload.ToArray());

    //    TryReadTlsCryptoFrames(protocol);
    //    var clientTransportParameters = tlsServer.ClientTransportParameters;
    //    var tlsTrafficSecret = tlsServer.Context?.SecurityParameters.TrafficSecretServer.Extract() ?? [];
    //    return tlsTrafficSecret;
    //}

    //private static void TryReadTlsCryptoFrames(TlsServerProtocol protocol)
    //{
    //    int availableBytes = protocol.GetAvailableOutputBytes();

    //    var temp = ArrayPool<byte>.Shared.Rent(availableBytes);
    //    var tempBuffer = temp.AsSpan();
    //    int actualLength = protocol.ReadOutput(temp, 0, availableBytes);
    //    Debug.Assert(actualLength == availableBytes);
    //    Debug.Assert(temp[5] == 0x02); // Server Hello
    //    var handshakeLength = BinaryPrimitives.ReadInt32BigEndian(tempBuffer[5..]) & 0x00FF_FFFF; // Length is 3 bytes only
    //    ArrayPool<byte>.Shared.Return(temp);
    //}

    internal static InitialPacket ParseHandshakePacket(QMemory packet, ReadOnlySpan<byte> label, ReadOnlySpan<byte> originalDcid)
    {
        // Initial packet's datagram size must be at least 1200 bytes.
        var buffer = packet.Span;
        if (buffer.Length < 1200)
            return new InitialPacket() { Raw = packet };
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
        if (!VariableLenghtIntegerDecoder.TryRead(buffer[offset..], out ulong length, out var packetLengthLength))
            throw new InvalidOperationException("Invalid length");

        var headerProtectionSampleOffset = offset + packetLengthLength + 4;
        var headerProtectionSample = buffer.Slice(headerProtectionSampleOffset, 16);

        Span<byte> clientInitialSecret = stackalloc byte[32];
        Span<byte> mask = stackalloc byte[16];
        QuicProtection.CalculateHeaderProtectionMask(originalDcid, label, clientInitialSecret);
        QuicProtection.GenerateAesHpMask(clientInitialSecret, headerProtectionSample, mask);

        var unmaskedmaskHeader = mask[0] ^ buffer[0];

        // Write the unmasked value back
        buffer[0] = (byte)((buffer[0] & 0xF0) | (unmaskedmaskHeader & 0x0F));

        //int reservedBits = (unmaskedmaskHeader & 0b000_1100) >> 2;
        int packetNumberLength = (unmaskedmaskHeader & 0b000_0011) + 1;

        // Packet number decoding: 1-4 bytes.
        for (int i = 0; i < packetNumberLength; i++)
            buffer[offset + packetLengthLength + i] = (byte)(buffer[offset + packetLengthLength + i] ^ mask[i + 1]);
        ReadOnlySpan<byte> packetNumber = buffer.Slice(offset + packetLengthLength, packetNumberLength);

        // Packet protection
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
            DestinationConnectionId = dcid,
            SourceConnectionId = scid,
            PacketNumberRaw = packetNumber,
            PayloadOffset = packetPayloadStart,
            PayloadLength = packetPayloadLength,
            Raw = packet
        };
    }
}