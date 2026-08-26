namespace CHttpServer.Quic;

public class QuicStream : Stream
{
    private readonly StreamType _type;
    private readonly QuicConnection _connection;

    public override bool CanRead => throw new NotImplementedException();

    public override bool CanSeek => throw new NotImplementedException();

    public override bool CanWrite => throw new NotImplementedException();

    public override long Length => throw new NotImplementedException();

    public override long Position { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }

    public override void Flush()
    {
        throw new NotImplementedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        throw new NotImplementedException();
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        throw new NotImplementedException();
    }

    public override void SetLength(long value)
    {
        throw new NotImplementedException();
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        throw new NotImplementedException();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
    }

    internal QuicStream(StreamType type, QuicConnection connection)
    {
        WritesClosed = Task.CompletedTask;
        ReadsClosed = Task.CompletedTask;
        _type = type;
        _connection = connection;
    }

    public void Abort()
    {
        // Receive a STOP_SENDING or application decides to abort.
        if (SendState != SendingStreamState.Ready
            && SendState != SendingStreamState.Send
            && SendState != SendingStreamState.DataSent)
            return;

        // Send RESET_STREAM frame.

        SendState = SendingStreamState.ResetSent;
    }

    public Task WritesClosed { get; }

    public Task ReadsClosed { get; }

    public long StreamId { get; set; }

    public bool IsServer => (StreamId & 0b01) == 1;

    public bool IsUnidirectional => (StreamId & 0b10) == 2;

    internal SendingStreamState SendState { get; set; }

    internal ReceivingStreamState ReceivingState { get; set; }

    internal void InitiateSendingStream()
    {
        if (SendState != SendingStreamState.Ready)
            return;
        SendState = SendingStreamState.Send;
        StreamId = _connection.StreamIdCounter.Next(_type);
    }

    internal void InitiateRecevingStream()
    {
        if (ReceivingState != ReceivingStreamState.Init)
            return;
        ReceivingState = ReceivingStreamState.Receiving;
    }
}

internal enum SendingStreamState
{
    Init,
    Ready,
    Send,
    DataSent, // Only retransmit
    ResetSent,
    DataReceived, // All data acknowledged
    ResetReceived,
}

internal enum ReceivingStreamState
{
    Init,
    Receiving,
    SizeKnown, // FIN received
    DataReceived,
    DataRead,
    ResetReceived, // Terminate data to app
    ResetRead
}

internal enum StreamType
{
    ClientInitiatedBidirectional = 0,
    ServerInitiatedBidirectional = 1,
    ClientInitiatedUnidirectional = 2,
    ServerInitiatedUnidirectional = 3
}