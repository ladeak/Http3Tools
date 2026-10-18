using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using static CHttpServer.Quic.ArrayPoolManager;

namespace CHttpServer.Quic;

internal struct QMemory
{
    public QMemory(byte[] buffer) : this(buffer, buffer.Length)
    {
    }

    public QMemory(byte[] buffer, int length)
    {
        Buffer = buffer;
        Length = length;
    }

    public QMemory(byte[] buffer, int start, int length)
    {
        Buffer = buffer;
        StartIndex = start;
        Length = length;
    }

    public QMemory(QMemory data, int start, int length)
    {
        Buffer = data.Buffer;
        StartIndex = start;
        Length = length;
    }

    public byte[] Buffer { get; } = [];

    public int StartIndex
    {
        get => field;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 0);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, Buffer.Length);
            field = value;
        }
    }

    public int Length
    {
        get => field;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(Buffer.Length - StartIndex, value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, Buffer.Length);
            field = value;
        }
    }

    public Span<byte> Span => Buffer.AsSpan(StartIndex, Length);

    public Memory<byte> Memory => Buffer.AsMemory(StartIndex, Length);
}

internal class ArrayPoolManager(ArrayPool<byte> arrayPool)
{
    public static ArrayPoolManager Shared { get; } = new ArrayPoolManager(ArrayPool<byte>.Shared);

    internal sealed class PooledArrayOwner : IDisposable
    {
        private bool _disposed = false;

        public PooledArrayOwner(ArrayPoolManager? source, byte[] buffer) : this(source, buffer, buffer.Length)
        {
        }

        public PooledArrayOwner(ArrayPoolManager? source, byte[] buffer, int length)
        {
            Source = source;
            Buffer = buffer;
            Length = length;
        }

        public ArrayPoolManager? Source { get; }

        public byte[] Buffer { get; }

        public int StartIndex
        {
            get => field;
            set
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(value, 0);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(Buffer.Length, value + Length);
                field = value;
            }
        }

        public int Length
        {
            get => field;
            set
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(Buffer.Length - StartIndex, value);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(value, Buffer.Length);
                field = value;
            }
        }

        public Span<byte> Span => Buffer.AsSpan(StartIndex, Length);

        public Memory<byte> Memory => Buffer.AsMemory(StartIndex, Length);

        public void Dispose()
        {
            if (_disposed)
            {
                Debug.Fail("Double dispose");
                return;
            }
            _disposed = true;
            Source?.Return(this);
        }
    }

    public PooledArrayOwner Rent(int minimumLength)
    {
        var buffer = arrayPool.Rent(minimumLength);
        return new PooledArrayOwner(this, buffer, buffer.Length);
    }

    public void Return(PooledArrayOwner arrayOwner)
    {
        arrayPool.Return(arrayOwner.Buffer);
    }
}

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
