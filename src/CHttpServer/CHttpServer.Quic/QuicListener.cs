using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using static CHttpServer.Quic.ArrayPoolManager;

namespace CHttpServer.Quic;

internal class ArrayPoolManager(ArrayPool<byte> arrayPool)
{
    public static ArrayPoolManager Shared { get; } = new ArrayPoolManager(ArrayPool<byte>.Shared);

    internal sealed class ArrayOwner : IDisposable
    {
        private bool _disposed = false;

        public ArrayOwner(ArrayPoolManager? source, byte[] buffer) : this(source, buffer, buffer.Length)
        {
        }

        public ArrayOwner(ArrayPoolManager? source, byte[] buffer, int length)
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
                ArgumentOutOfRangeException.ThrowIfGreaterThan(value, Length);
                field = value;
            }
        }

        private int _endIndex;
        public int EndIndex
        {
            get => _endIndex;
            set
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(value, 0);
                ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value, Buffer.Length);
                _endIndex = value;
                _length = value - StartIndex + 1;
            }
        }

        private int _length;
        public int Length
        {
            get => _length;
            set
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(value, 0);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(StartIndex + value, Buffer.Length);
                _length = value;
                _endIndex = StartIndex + value - 1;
            }
        }

        public Span<byte> Span => Buffer.AsSpan(StartIndex, Length);

        public Memory<byte> Memory => Buffer.AsMemory(StartIndex, Length);

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            Source?.Return(this);
        }
    }

    public ArrayOwner Rent(int minimumLength)
    {
        var buffer = arrayPool.Rent(minimumLength);
        return new ArrayOwner(this, buffer, buffer.Length);
    }

    public void Return(ArrayOwner arrayOwner)
    {
        arrayPool.Return(arrayOwner.Buffer);
    }
}

public sealed class QuicListenerSettings
{
    public required IPEndPoint Endpoint { get; set; }
    public int Backlog { get; set; }
}

public sealed class QuicListener : IDisposable
{
    internal const int MaxUpdMessageSize = 0x10000;
    private readonly Dictionary<string, QuicConnection> _connectionIdMap = new();
    private readonly Socket _socket;
    private readonly Timer _timer;
    private readonly ArrayPoolManager _memoryPool;
    private TaskCompletionSource<QuicConnection> _connectionRequest = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly QuicPacketWriter _quicPacketWriter;

    internal QuicListener(QuicListenerSettings settings, ArrayPoolManager? memoryPool = null)
    {
        _socket = new(AddressFamily.InterNetwork | AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp);
        _socket.DualMode = true;
        _socket.Bind(settings.Endpoint);
        _timer = new(Heartbeat, null, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        _memoryPool = memoryPool ?? ArrayPoolManager.Shared;
        _quicPacketWriter = new QuicPacketWriter(_socket);
    }

    public QuicListener(QuicListenerSettings settings) : this(settings, null) { }

    public async Task ListenAsync(CancellationToken token)
    {
        var remoteEndpoint = new IPEndPoint(IPAddress.Any, 0);
        while (!token.IsCancellationRequested)
        {
            var buffer = _memoryPool.Rent(MaxUpdMessageSize);
            var receiveResult = await _socket.ReceiveFromAsync(buffer.Buffer, SocketFlags.None, remoteEndpoint, token);
            buffer.Length = receiveResult.ReceivedBytes;
            ParseHeader(buffer, receiveResult);
        }
    }

    private void ParseHeader(ArrayOwner packet, SocketReceiveFromResult receiveFromResult)
    {
        var longHeaderForm = (packet.Span[0] & 0b1000_0000) != 0;
        if (longHeaderForm)
            ParseLongHeader(packet, receiveFromResult);
    }

    private void ParseLongHeader(ArrayOwner packet, SocketReceiveFromResult receiveFromResult)
    {
        Debug.Assert((packet.Span[0] & 0b0100_0000) != 0);
        int packetType = (packet.Span[0] & 0b011_0000) >> 4;
        if (packetType == 0)
        {
            var connection = QuicConnection.CreateFromInitialPacket(packet, receiveFromResult, _quicPacketWriter, _memoryPool);
            if (connection != null)
            {
                //_connectionIdMap.Add(
            }
        }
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
