using System.Diagnostics;

namespace CHttpServer.Quic.Data;

internal struct QMemory
{
    [DebuggerStepThrough]
    public QMemory(byte[] buffer) : this(buffer, buffer.Length)
    {
    }

    [DebuggerStepThrough]
    public QMemory(byte[] buffer, int length)
    {
        Buffer = buffer;
        Length = length;
    }

    [DebuggerStepThrough]
    public QMemory(byte[] buffer, int start, int length)
    {
        Buffer = buffer;
        StartIndex = start;
        Length = length;
    }

    [DebuggerStepThrough]
    public QMemory(QMemory data, int start, int length)
    {
        Buffer = data.Buffer;
        StartIndex = start;
        Length = length;
    }

    public byte[] Buffer { get; } = [];

    public int StartIndex
    {
        get => field;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 0);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, Buffer.Length);
            field = value;
        }
    }

    public int Length
    {
        get => field;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 0);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, Buffer.Length);
            field = value;
        }
    }

    public Span<byte> Span => Buffer.AsSpan(StartIndex, Length);

    public Memory<byte> Memory => Buffer.AsMemory(StartIndex, Length);
}
