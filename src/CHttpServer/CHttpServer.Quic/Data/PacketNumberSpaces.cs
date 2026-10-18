namespace CHttpServer.Quic.Data;

internal struct PacketNumberSpaces
{
    public ulong Initial { get; set; }
    public ulong Handshake { get; set; }
    public ulong ApplicationData { get; set; }
}
