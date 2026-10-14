namespace CHttpServer.Quic;

public class QuicException(ErrorType quicErrorType, string message) : Exception(message)
{
    public ErrorType QuicErrorType { get; } = quicErrorType;
}
