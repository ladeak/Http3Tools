using System.Buffers;

namespace CHttpServer.Quic.Data;

internal class ArrayPoolManager(ArrayPool<byte> arrayPool)
{
    public static ArrayPoolManager Shared { get; } = new ArrayPoolManager(ArrayPool<byte>.Shared);

    public PooledArrayOwner Rent(int minimumLength)
    {
        var buffer = arrayPool.Rent(minimumLength);
        return new PooledArrayOwner(this, buffer, buffer.Length);
    }

    public void Return(PooledArrayOwner arrayOwner)
    {
        arrayPool.Return(arrayOwner.Buffer);
    }
}
