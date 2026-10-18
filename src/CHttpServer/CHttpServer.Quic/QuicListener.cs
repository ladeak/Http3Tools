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
}

public sealed class QuicListener : IDisposable
{
    internal const int MaxUpdMessageSize = 0x10000;
    private readonly Dictionary<string, QuicConnection> _connectionIdMap = new();
    private readonly Socket _socket;
    private readonly Timer _timer;
    private TaskCompletionSource<QuicConnection> _connectionRequest = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly QuicPacketWriter _quicPacketWriter;
    private readonly X509Certificate2 _certificate;

    internal QuicListener(QuicListenerSettings settings)
    {
        _socket = new(AddressFamily.InterNetwork | AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp);
        _socket.DualMode = true;
        _socket.Bind(settings.Endpoint);
        _timer = new(Heartbeat, null, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        _quicPacketWriter = new QuicPacketWriter(_socket);
        _certificate = settings.Certificate;
    }

    public async Task ListenAsync(CancellationToken token)
    {
        try
        {
            var writing = _quicPacketWriter.Run(token);
            await ListenAsyncCore(token);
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
        var longHeaderForm = (packet.Span[0] & 0b1000_0000) != 0;
        if (longHeaderForm)
            ParseLongHeader(packet, receiveFromResult);
    }

    private void ParseLongHeader(QMemory packet, SocketReceiveFromResult receiveFromResult)
    {
        Debug.Assert((packet.Span[0] & 0b0100_0000) != 0);
        int packetType = (packet.Span[0] & 0b011_0000) >> 4;
        if (packetType == 0)
        {
            var connection = QuicConnection.CreateFromInitialPacket(packet, receiveFromResult, _quicPacketWriter, _certificate);
            if (connection != null)
            {
                //_connectionIdMap.Add(
            }
        }
        // else start on a separate thread?
    }

    public async Task<QuicConnection> AcceptConnectionAsync(CancellationToken token)
    {
        var connection = await _connectionRequest.Task;
        _connectionRequest = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return connection;
    }

    public void Heartbeat(object? state)
    {
        // PING frames on connectionse
    }

    public void Dispose()
    {
        _timer.Dispose();
        _socket.Close();
    }
}
