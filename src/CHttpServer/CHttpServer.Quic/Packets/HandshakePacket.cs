using CHttpServer.Quic.Data;

namespace CHttpServer.Quic.Packets;

internal ref struct ServerHandshakePacket
{
    public ulong PacketNumber { get; init; }
    public ReadOnlyMemory<byte> DestinationConnectionId { get; init; }
    public ReadOnlyMemory<byte> SourceConnectionId { get; init; }
    public int PayloadOffset { get; set; }
    public int PayloadLength { get; set; }
    public PooledArrayOwner Raw { get; init; }
}

internal ref struct ClientHandshakePacket
{
    public ulong PacketNumber => QuicPacketHeaderParser.ParsePacketNumber(PacketNumberRaw);
    public ReadOnlySpan<byte> PacketNumberRaw { get; init; }
    public ReadOnlyMemory<byte> DestinationConnectionId { get; init; }
    public ReadOnlyMemory<byte> SourceConnectionId { get; init; }
    public int PayloadOffset { get; set; }
    public int PayloadLength { get; set; }
    public int PacketNumberLength { get; set; }
    public ReadOnlyMemory<byte> InitialSecret { get; set; }
    public required QMemory Raw { get; init; }
}
