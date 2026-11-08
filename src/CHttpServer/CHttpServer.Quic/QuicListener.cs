using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using CHttpServer.Quic.Data;

namespace CHttpServer.Quic;

public sealed class QuicListenerSettings
{
    public required IPEndPoint Endpoint { get; set; }
    public int Backlog { get; set; }
    public X509Certificate2 Certificate { get; set; } = X509CertificateLoader.LoadPkcs12FromFile("testCert.pfx", "testPassword", X509KeyStorageFlags.Exportable);
    public byte[] ApplicationProtocol { get; set; } = [];

    internal QuicConnectionSettings AsConnectionSettings()
    {
        return new QuicConnectionSettings()
        {
            Backlog = Backlog,
            Certificate = Certificate,
            ApplicationProtocol = [.. ApplicationProtocol]
        };
    }
}

public sealed class QuicConnectionSettings
{
    public int Backlog { get; set; }
    public required X509Certificate2 Certificate { get; set; } = X509CertificateLoader.LoadPkcs12FromFile("testCert.pfx", "testPassword", X509KeyStorageFlags.Exportable);
    public byte[] ApplicationProtocol { get; set; } = [];
}

public sealed class QuicListener : IDisposable
{
    internal const int MaxUpdMessageSize = 0x10000;
    private readonly Dictionary<ReadOnlyMemory<byte>, QuicConnection> _connectionIdMap = new(ReadOnlyMemoryOrdinalComparer.Instance);
    private readonly Socket _socket;
    private readonly Timer _timer;
    private readonly CancellationTokenSource _cts = new();
    private readonly QuicPacketWriter _quicPacketWriter;
    private readonly QuicListenerSettings _settings;

    internal QuicListener(QuicListenerSettings settings)
    {
        _socket = new(AddressFamily.InterNetwork | AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp)
        {
            DualMode = true
        };
        _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.DontFragment, true);
        _socket.Bind(settings.Endpoint);
        _timer = new(Heartbeat, null, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        _quicPacketWriter = new QuicPacketWriter(_socket);
        _settings = settings;
    }

    public async Task ListenAsync(CancellationToken token)
    {
        token.Register(() => _cts.Cancel());
        try
        {
            var writing = _quicPacketWriter.Run(_cts.Token);
            await ListenAsyncCore(_cts.Token);
            await writing;
        }
        catch (OperationCanceledException)
        {
            // Shutdown
        }
    }

    private async Task ListenAsyncCore(CancellationToken token)
    {
        var remoteEndpoint = new IPEndPoint(IPAddress.Any, 0);
        while (!token.IsCancellationRequested)
        {
            var buffer = new QMemory(new byte[MaxUpdMessageSize]);
            var receiveResult = await _socket.ReceiveFromAsync(buffer.Buffer, SocketFlags.None, remoteEndpoint, token);
            buffer.Length = receiveResult.ReceivedBytes;
            ParseHeader(buffer, receiveResult);
        }
    }

    private void ParseHeader(QMemory packet, SocketReceiveFromResult receiveFromResult)
    {
        try
        {
            var longHeaderForm = (packet.Span[0] & 0b1000_0000) != 0;
            if (longHeaderForm)
                ParseLongHeader(packet, receiveFromResult);
            else
                Debugger.Break(); // Short header, 1-RTT packets
        }
        catch (Exception ex)
        {
            throw;
        }
    }

    private void ParseLongHeader(QMemory packet, SocketReceiveFromResult receiveFromResult)
    {
        Debug.Assert((packet.Span[0] & 0b0100_0000) != 0);
        int packetType = (packet.Span[0] & 0b011_0000) >> 4;
        if (packetType == 0) // Initial Packet
        {
            var destinationConnectionId = QuicPacketHeaderParser.ParseDestinationConnectionId(packet);

            if (_connectionIdMap.TryGetAlternateLookup<ReadOnlySpan<byte>>(out var lookup)
                && lookup.TryGetValue(destinationConnectionId, out var connection))
            {
                var originalDestinationConnectionId = connection.OriginalDestinationConnectionId;
                var initialPacket = QuicPacketHeaderParser.ParseClientInitialHeader(packet, originalDestinationConnectionId);
                connection.ProcessBurstInitialPacket(initialPacket);
            }
            else
            {
                var initialPacket = QuicPacketHeaderParser.ParseInitialHeader(packet);
                connection = QuicConnection.CreateFromInitialPacket(initialPacket, receiveFromResult, _quicPacketWriter, _settings.AsConnectionSettings());
                if (connection != null)
                {
                    _connectionIdMap.Add(connection.ServerConnectionId, connection);
                    _connectionIdMap.Add(connection.OriginalDestinationConnectionId, connection);
                }
            }
        }
        else if (packetType == 2) // Handshake Packet
        {
            var destinationConnectionId = QuicPacketHeaderParser.ParseDestinationConnectionId(packet);
            if (!_connectionIdMap.TryGetAlternateLookup<ReadOnlySpan<byte>>(out var lookup)
                || !lookup.TryGetValue(destinationConnectionId, out var connection))
                return;
            var handshakePacket = QuicPacketHeaderParser.ParseHandshakeHeader(packet, connection.ClientEncryptionKeys.HandshakeTrafficSecret, connection.ClientEncryptionKeys.CipherSuite);
            connection.ProcessHandshakePacket(handshakePacket);
        }
        else if (packetType == 1) // 0-RTT packet
        {
            throw new NotSupportedException();
        }
    }

    public void Heartbeat(object? state)
    {
        // PING frames on connectionse
    }

    public void Dispose()
    {
        _cts.Cancel();
        _timer.Dispose();
        _socket.Close();
    }
}

internal sealed class ReadOnlyMemoryOrdinalComparer :
            IAlternateEqualityComparer<ReadOnlySpan<byte>, ReadOnlyMemory<byte>>,
            IEqualityComparer<ReadOnlyMemory<byte>>
{
    public static readonly ReadOnlyMemoryOrdinalComparer Instance = new();

    public bool Equals(ReadOnlyMemory<byte> left, ReadOnlyMemory<byte> right) =>
        left.Span.SequenceEqual(right.Span);

    public int GetHashCode(ReadOnlyMemory<byte> value) => ComputeHashCode(value.Span);

    ReadOnlyMemory<byte> IAlternateEqualityComparer<ReadOnlySpan<byte>, ReadOnlyMemory<byte>>.Create(ReadOnlySpan<byte> span) =>
        span.ToArray();

    bool IAlternateEqualityComparer<ReadOnlySpan<byte>, ReadOnlyMemory<byte>>.Equals(
        ReadOnlySpan<byte> span,
         ReadOnlyMemory<byte> target) =>
        span.SequenceEqual(target.Span);

    int IAlternateEqualityComparer<ReadOnlySpan<byte>, ReadOnlyMemory<byte>>.GetHashCode(ReadOnlySpan<byte> span) =>
        ComputeHashCode(span);

    private static int ComputeHashCode(ReadOnlySpan<byte> value)
    {
        if (value.Length == 16)
            return new Guid(value).GetHashCode();
        return BinaryPrimitives.ReadInt32LittleEndian(value);
    }
}