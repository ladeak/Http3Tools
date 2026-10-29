using CHttpServer.Quic.Crypto;
using CHttpServer.Quic.Data;
using Xunit;

namespace CHttpServer.Quic.Tests;

public class CryptoOffsetBufferTests
{
    [Fact]
    public void OffsetZero_EmptyData_SingleFrame()
    {
        var sut = new CryptoOffsetBuffer();
        var result = sut.Insert(0, new QMemory([]));
        Assert.Equal(0, result.TotalLength);
        Assert.Single(result.Data);
        Assert.Equal(0, result.Data.Single().Length);
    }

    [Fact]
    public void OffsetZero_WithData_SingleFrame()
    {
        var sut = new CryptoOffsetBuffer();
        var data = new byte[10];
        var result = sut.Insert(0, new QMemory(data));
        Assert.Equal(data.Length, result.TotalLength);
        Assert.Single(result.Data);
        Assert.Equal(data.Length, result.Data.Single().Length);
    }

    [Fact]
    public void NoGap_TwoSegments()
    {
        var sut = new CryptoOffsetBuffer();

        var data1 = new byte[11];
        var result = sut.Insert(10, new QMemory(data1));
        Assert.Equal(0, result.TotalLength);
        Assert.Empty(result.Data);

        var data0 = new byte[10];
        result = sut.Insert(0, new QMemory(data0));

        Assert.Equal(data0.Length + data1.Length, result.TotalLength);
        Assert.Equal(2, result.Data.Count);
        Assert.Equal(data0.Length, result.Data.First().Length);
        Assert.Equal(data1.Length, result.Data.Last().Length);
    }

    [Fact]
    public void WithGapAtThird_TwoSegments()
    {
        var sut = new CryptoOffsetBuffer();

        var data1 = new byte[11];
        var result = sut.Insert(10, new QMemory(data1));
        Assert.Equal(0, result.TotalLength);
        Assert.Empty(result.Data);

        var data2 = new byte[11];
        result = sut.Insert(22, new QMemory(data2)); // one gap
        Assert.Equal(0, result.TotalLength);
        Assert.Empty(result.Data);

        var data0 = new byte[10];
        result = sut.Insert(0, new QMemory(data0));

        Assert.Equal(data0.Length + data1.Length, result.TotalLength);
        Assert.Equal(2, result.Data.Count);
        Assert.Equal(data0.Length, result.Data.First().Length);
        Assert.Equal(data1.Length, result.Data.Last().Length);
    }

    [Fact]
    public void WithGapAtFirst_TwoSegments()
    {
        var sut = new CryptoOffsetBuffer();

        var data2 = new byte[11];
        var result = sut.Insert(11, new QMemory(data2));
        Assert.Equal(0, result.TotalLength);
        Assert.Empty(result.Data);

        var data3 = new byte[12];
        result = sut.Insert(22, new QMemory(data3));
        Assert.Equal(0, result.TotalLength);
        Assert.Empty(result.Data);

        var data0 = new byte[10];
        result = sut.Insert(0, new QMemory(data0));
        Assert.Equal(data0.Length, result.TotalLength);
        Assert.Single(result.Data);
        Assert.Equal(data0.Length, result.Data.Single().Length);

        var data1 = new byte[1];
        result = sut.Insert(10, new QMemory(data1));
        Assert.Equal(data1.Length + data2.Length + data3.Length, result.TotalLength);
        Assert.Equal(3, result.Data.Count);
        Assert.Equal(data1.Length, result.Data.First().Length);
        Assert.Equal(data3.Length, result.Data.Last().Length);
    }

    [Fact]
    public void InsertNegativeOffset_Ignores()
    {
        var sut = new CryptoOffsetBuffer();

        var data = new byte[10];
        var result = sut.Insert(0, new QMemory(data));
        Assert.Equal(data.Length, result.TotalLength);
        Assert.Single(result.Data);
        Assert.Equal(data.Length, result.Data.Single().Length);

        result = sut.Insert(2, new QMemory([]));
        Assert.Equal(0, result.TotalLength);
        Assert.Empty(result.Data);
    }
}
