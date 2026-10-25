using CHttpServer.Quic.Data;

namespace CHttpServer.Quic.Crypto;

internal sealed class CryptoOffsetBuffer
{
    private int _currentOffset = 0;

    private readonly Dictionary<int, QMemory> _buffer = new();

    internal (IReadOnlyCollection<QMemory> Data, int TotalLength) Insert(int offset, QMemory data)
    {
        if (_currentOffset > offset)
            return ([], 0);
        else if (_currentOffset < offset)
        {
            _buffer.TryAdd(offset, data);
            return ([], 0);
        }

        List<QMemory> segments = [data];
        int totalLength = data.Length;
        _currentOffset += data.Length;
        while (_buffer.TryGetValue(_currentOffset, out var segment))
        {
            _buffer.Remove(_currentOffset);
            _currentOffset += segment.Length;
            segments.Add(segment);
            totalLength += segment.Length;
        }
        return (segments, totalLength);
    }

    internal void Add(int offset, QMemory data)
    {
        _buffer.TryAdd(offset, data);
    }

    internal (IReadOnlyCollection<QMemory> Data, int TotalLength) ReadAll()
    {
        List<QMemory> segments = [];
        int totalLength = 0;
        while (_buffer.TryGetValue(_currentOffset, out var segment))
        {
            _buffer.Remove(_currentOffset);
            _currentOffset += segment.Length;
            segments.Add(segment);
            totalLength += segment.Length;
        }
        return (segments, totalLength);
    }
}