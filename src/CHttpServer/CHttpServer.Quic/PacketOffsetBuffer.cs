using CHttpServer.Quic.Data;

namespace CHttpServer.Quic;

internal sealed class PacketOffsetBuffer
{
    private ulong _currentPacketNumber = 0;

    private readonly Dictionary<ulong, QMemory> _buffer = new();

    internal IReadOnlyCollection<QMemory> Insert(ulong packetNumber, QMemory data)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(packetNumber, _currentPacketNumber);
        if (_currentPacketNumber != packetNumber)
        {
            _buffer.TryAdd(packetNumber, data);
            return [];
        }

        List<QMemory> segments = [data];
        _currentPacketNumber++;
        while (_buffer.TryGetValue(_currentPacketNumber, out var segment))
        {
            _buffer.Remove(_currentPacketNumber);
            _currentPacketNumber++;
            segments.Add(segment);
        }
        return segments;
    }
}