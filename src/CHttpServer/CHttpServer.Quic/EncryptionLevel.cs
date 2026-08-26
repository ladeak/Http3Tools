namespace CHttpServer.Quic;

internal enum EncryptionLevel
{
    Initial,
    Handshake,
    OneRTT,
    ZeroRTT
}
