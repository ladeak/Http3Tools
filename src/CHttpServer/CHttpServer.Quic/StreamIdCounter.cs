namespace CHttpServer.Quic;

internal class StreamIdCounter
{
    private long _clientInitiatedBidirectional = 0;
    private long _serverInitiatedBidirectional = 1;
    private long _clientInitiatedUnidirectional = 2;
    private long _serverInitiatedUnidirectional = 3;

    public long Next(StreamType streamType)
    {
        return streamType switch
        {
            StreamType.ClientInitiatedBidirectional => Interlocked.Add(ref _clientInitiatedBidirectional, 4),
            StreamType.ServerInitiatedBidirectional => Interlocked.Add(ref _serverInitiatedBidirectional, 4),
            StreamType.ClientInitiatedUnidirectional => Interlocked.Add(ref _clientInitiatedUnidirectional, 4),
            StreamType.ServerInitiatedUnidirectional => Interlocked.Add(ref _serverInitiatedUnidirectional, 4),
        };
    }
}
