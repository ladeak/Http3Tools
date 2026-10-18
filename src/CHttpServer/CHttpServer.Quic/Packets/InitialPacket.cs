using CHttpServer.Quic.Data;

namespace CHttpServer.Quic.Packets;

internal ref struct InitialPacket
{
    public required bool IsParsed { get; init; }
    public required bool IsCompleted { get; init; }
    public ulong PacketNumber { get; init; }
    public ReadOnlyMemory<byte> DestinationConnectionId { get; init; }
    public ReadOnlyMemory<byte> SourceConnectionId { get; init; }
    public int PayloadOffset { get; set; }
    public int PayloadLength { get; set; }
    public required QMemory Raw { get; init; }
}
