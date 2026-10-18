using CHttpServer.Quic.Data;

namespace CHttpServer.Quic.Packets;

internal ref struct ServerInitialPacket
{
    public ulong PacketNumber { get; init; }
    public ReadOnlyMemory<byte> DestinationConnectionId { get; init; }
    public ReadOnlyMemory<byte> SourceConnectionId { get; init; }
    public int PayloadOffset { get; set; }
    public int PayloadLength { get; set; }
    public required PooledArrayOwner Raw { get; init; }
}
