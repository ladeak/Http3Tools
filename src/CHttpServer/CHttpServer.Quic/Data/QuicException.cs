namespace CHttpServer.Quic.Data;

public class QuicException : Exception
{
    public ErrorType QuicErrorType { get; }

    public QuicException(ErrorType quicErrorType) : this(quicErrorType, "QUIC Exception with Error Type")
    {

    }

    public QuicException(ErrorType quicErrorType, string message) : base(message)
    {
        QuicErrorType = quicErrorType;
    }
}
