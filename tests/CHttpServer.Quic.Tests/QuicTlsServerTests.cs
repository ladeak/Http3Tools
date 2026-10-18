using System.Security.Cryptography.X509Certificates;
using CHttpServer.Quic.Crypto;
using CHttpServer.Quic.Data;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using Xunit;

namespace CHttpServer.Quic.Tests;

public sealed class QuicTlsServerTests
{
    [Fact]
    public void ReadWriteTest()
    {
        var input = new TransportParameters()
        {
            DisableActiveMigration = true,
            InitialMaxData = 1000,
            InitialSourceConnectionId = [4, 5, 6],
        };
        var crypto = new BcTlsCrypto(new SecureRandom());
        var sut = new QuicTlsServer(crypto,
            X509CertificateLoader.LoadPkcs12FromFile("testCert.pfx", "testPassword", X509KeyStorageFlags.Exportable),
            input);

        var extensions = sut.BuildServerTransportParameters();
        sut.ProcessTransportParameters(extensions);
        var parameters = sut.ClientTransportParameters;

        Assert.Equal(input.DisableActiveMigration, parameters.DisableActiveMigration);
        Assert.True(parameters.DisableActiveMigration);
        Assert.Equal(input.InitialMaxData, parameters.InitialMaxData);
        Assert.True(input.InitialSourceConnectionId.SequenceEqual(parameters.InitialSourceConnectionId));
        Assert.Equal(input.ActiveConnectionIdLimit, parameters.ActiveConnectionIdLimit);
        Assert.Equal(2, parameters.ActiveConnectionIdLimit);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(13)]
    [InlineData(16)]
    public void ProcessTransportParameters_ProhibitiedClientPropertiesThrows(int id)
    {
        var input = new byte[3];
        VariableLenghtIntegerDecoder.TryWrite(input, id, out _);
        input[1] = 1;
        var crypto = new BcTlsCrypto(new SecureRandom());
        var sut = new QuicTlsServer(crypto,
            X509CertificateLoader.LoadPkcs12FromFile("testCert.pfx", "testPassword", X509KeyStorageFlags.Exportable),
            new());

        Assert.Throws<InvalidOperationException>(() => sut.ProcessTransportParameters(input));
    }

    [Fact]
    public void ProcessTransportParameters_InvalidDataThrows()
    {
        var input = new byte[3];
        VariableLenghtIntegerDecoder.TryWrite(input, 1, out _);
        input[1] = 2;
        var crypto = new BcTlsCrypto(new SecureRandom());
        var sut = new QuicTlsServer(crypto,
            X509CertificateLoader.LoadPkcs12FromFile("testCert.pfx", "testPassword", X509KeyStorageFlags.Exportable),
            new());

        Assert.Throws<InvalidOperationException>(() => sut.ProcessTransportParameters(input));

        input = new byte[1];
        VariableLenghtIntegerDecoder.TryWrite(input, 257, out _);
        Assert.Throws<InvalidOperationException>(() => sut.ProcessTransportParameters(input));

        input = new byte[1];
        VariableLenghtIntegerDecoder.TryWrite(input, 1, out _);
        Assert.Throws<InvalidOperationException>(() => sut.ProcessTransportParameters(input));

        input = new byte[2];
        VariableLenghtIntegerDecoder.TryWrite(input, 1, out _);
        input[1] = 0b1100_1111;
        Assert.Throws<InvalidOperationException>(() => sut.ProcessTransportParameters(input));
    }

    [Fact]
    public void ServerTransportParametersAreWritten()
    {
        // Parameters also used by the client are set to 1.
        var input = new TransportParameters()
        {
            MaxIdleTimeoutMs = 1,
            MaxUpdPayloadSize = 3,
            InitialMaxData = 4,
            InitialMaxStreamDataBidiLocal = 5,
            InitialMaxStreamDataBidiRemote = 6,
            InitialMaxStreamDataUni = 7,
            InitialMaxStreamsBidi = 8,
            InitialMaxStreamsUni = 9,
            AckDelayExponent = 10,
            MaxAckDelayMs = 11,
            DisableActiveMigration = false,
            ActiveConnectionIdLimit = 14,
            InitialSourceConnectionId = [15],

            //Server sent parameters
            OriginalDestinationConnectionId = new byte[] { 101, 102, 103 },
            StatelessResetToken = [104, 105, 106],
            PreferredAddress = [107, 108, 109],
            RetrySourceConnectionId = [110, 111, 112]
        };
        var crypto = new BcTlsCrypto(new SecureRandom());
        var sut = new QuicTlsServer(crypto,
            X509CertificateLoader.LoadPkcs12FromFile("testCert.pfx", "testPassword", X509KeyStorageFlags.Exportable),
            input);

        var extensions = sut.BuildServerTransportParameters();
        Assert.NotEqual(-1, MemoryExtensions.IndexOf(extensions, [(byte)0, (byte)3, (byte)101, (byte)102, (byte)103]));
        Assert.NotEqual(-1, MemoryExtensions.IndexOf(extensions, [(byte)2, (byte)3, (byte)104, (byte)105, (byte)106]));
        Assert.NotEqual(-1, MemoryExtensions.IndexOf(extensions, [(byte)13, (byte)3, (byte)107, (byte)108, (byte)109]));
        Assert.NotEqual(-1, MemoryExtensions.IndexOf(extensions, [(byte)16, (byte)3, (byte)110, (byte)111, (byte)112]));
        Assert.Equal(-1, MemoryExtensions.IndexOf(extensions, [(byte)12, (byte)0]));

        Assert.NotEqual(-1, MemoryExtensions.IndexOf(extensions, [(byte)1, (byte)1, (byte)1]));
        Assert.NotEqual(-1, MemoryExtensions.IndexOf(extensions, [(byte)3, (byte)1, (byte)3]));
        Assert.NotEqual(-1, MemoryExtensions.IndexOf(extensions, [(byte)4, (byte)1, (byte)4]));
        Assert.NotEqual(-1, MemoryExtensions.IndexOf(extensions, [(byte)5, (byte)1, (byte)5]));
        Assert.NotEqual(-1, MemoryExtensions.IndexOf(extensions, [(byte)6, (byte)1, (byte)6]));
        Assert.NotEqual(-1, MemoryExtensions.IndexOf(extensions, [(byte)7, (byte)1, (byte)7]));
        Assert.NotEqual(-1, MemoryExtensions.IndexOf(extensions, [(byte)8, (byte)1, (byte)8]));
        Assert.NotEqual(-1, MemoryExtensions.IndexOf(extensions, [(byte)9, (byte)1, (byte)9]));
        Assert.NotEqual(-1, MemoryExtensions.IndexOf(extensions, [(byte)10, (byte)1, (byte)10]));
        Assert.NotEqual(-1, MemoryExtensions.IndexOf(extensions, [(byte)11, (byte)1, (byte)11]));
        Assert.NotEqual(-1, MemoryExtensions.IndexOf(extensions, [(byte)14, (byte)1, (byte)14]));
        Assert.NotEqual(-1, MemoryExtensions.IndexOf(extensions, [(byte)15, (byte)1, (byte)15]));

        input = new TransportParameters() { DisableActiveMigration = true };
        sut = new QuicTlsServer(crypto,
            X509CertificateLoader.LoadPkcs12FromFile("testCert.pfx", "testPassword", X509KeyStorageFlags.Exportable),
            input);
        extensions = sut.BuildServerTransportParameters();
        Assert.NotEqual(-1, MemoryExtensions.IndexOf(extensions, [(byte)12, (byte)0]));
    }
}
