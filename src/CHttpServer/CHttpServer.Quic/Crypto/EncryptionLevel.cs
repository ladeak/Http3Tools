namespace CHttpServer.Quic.Crypto;

internal enum EncryptionLevel
{
    Initial,
    Handshake,
    OneRTT,
    ZeroRTT
}
