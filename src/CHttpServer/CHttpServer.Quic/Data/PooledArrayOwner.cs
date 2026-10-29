using System.Diagnostics;

namespace CHttpServer.Quic.Data;

internal sealed class PooledArrayOwner : IDisposable
{
    private bool _disposed = false;

    [DebuggerStepThrough]
    public PooledArrayOwner(ArrayPoolManager? source, byte[] buffer) : this(source, buffer, buffer.Length)
    {
    }

    [DebuggerStepThrough]
    public PooledArrayOwner(ArrayPoolManager? source, byte[] buffer, int length)
    {
        Source = source;
        Buffer = buffer;
        Length = length;
    }

    public ArrayPoolManager? Source { get; }

    public byte[] Buffer { get; }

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

    public void Dispose()
    {
        if (_disposed)
        {
            Debug.Fail("Double dispose");
            return;
        }
        _disposed = true;
        Source?.Return(this);
    }
}
