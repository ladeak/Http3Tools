namespace CHttpServer.Quic.Data;

public class QuicException(ErrorType quicErrorType, string message) : Exception(message)
{
    public ErrorType QuicErrorType { get; } = quicErrorType;
}
