using System.Net.Security;
using System.Runtime.CompilerServices;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl;

namespace CHttpServer.Quic.Crypto;

internal sealed class QuicTlsServerProtocol : TlsServerProtocol, IDisposable
{
    private readonly PooledArrayBufferWriter<byte> _initialHandshakeData = new();
    private readonly PooledArrayBufferWriter<byte> _handshakeData = new();
    private readonly PooledArrayBufferWriter<byte> _applicationHandshakeData = new();
    private int _outgoingMessageBytesRemaining;
    private EncryptionLevel _outgoingMessageEncryptionLevel;

    internal byte[] ClientHandshakeTrafficSecret { get; private set; } = [];
    internal byte[] ServerHandshakeTrafficSecret { get; private set; } = [];
    internal TlsCipherSuite CypherSuite { get; private set; } = TlsCipherSuite.TLS_AES_128_GCM_SHA256; // Default for initial

    protected override void Send13EncryptedExtensionsMessage(IDictionary<int, byte[]> serverExtensions)
    {
        var securityParameters = Context.SecurityParameters;
        ClientHandshakeTrafficSecret = CopySecret(securityParameters.TrafficSecretClient);
        ServerHandshakeTrafficSecret = CopySecret(securityParameters.TrafficSecretServer);
        CypherSuite = (TlsCipherSuite)Context.SecurityParameters.CipherSuite;
        base.Send13EncryptedExtensionsMessage(serverExtensions);
    }

    protected override void WriteRecord(short type, byte[] buffer, int offset, int length) =>
        WriteTlsContent(type, buffer.AsSpan(offset, length));

    protected override void WriteRecord(short type, ReadOnlySpan<byte> buffer) =>
        WriteTlsContent(type, buffer);

    internal (ReadOnlyMemory<byte> Initial, ReadOnlyMemory<byte> Handshake, ReadOnlyMemory<byte> Application) TakeHandshakeData()
    {
        var initial = _initialHandshakeData.WrittenMemory;
        var handshake = _handshakeData.WrittenMemory;
        var application = _applicationHandshakeData.WrittenMemory;
        return (initial, handshake, application);
    }

    private void WriteTlsContent(short type, ReadOnlySpan<byte> content)
    {
        if (type == 20)
            return;

        if (type != 22)
            throw new IOException("TLS content type cannot be emitted by the QUIC TLS adapter.");

        if (_outgoingMessageBytesRemaining == 0)
        {
            if (content.Length < 4)
                throw new IOException("TLS handshake output did not contain a complete handshake header.");

            _outgoingMessageEncryptionLevel = content[0] switch
            {
                2 => EncryptionLevel.Initial,
                4 or 24 => EncryptionLevel.OneRTT,
                _ => EncryptionLevel.Handshake
            };
            int bodyLength = (content[1] << 16) | (content[2] << 8) | content[3];
            _outgoingMessageBytesRemaining = checked(4 + bodyLength);
        }

        if (content.Length > _outgoingMessageBytesRemaining)
            throw new IOException("TLS record output crossed a handshake message boundary.");

        var destination = _outgoingMessageEncryptionLevel switch
        {
            EncryptionLevel.Initial => _initialHandshakeData,
            EncryptionLevel.Handshake => _handshakeData,
            EncryptionLevel.OneRTT => _applicationHandshakeData,
            _ => throw new InvalidOperationException("Unsupported QUIC TLS encryption level.")
        };
        content.CopyTo(destination.GetSpan(content.Length));
        destination.Advance(content.Length);
        _outgoingMessageBytesRemaining -= content.Length;
    }

    private static byte[] CopySecret(TlsSecret secret)
    {
        if (secret is AbstractTlsSecret abstractSecret)
            return ReadValue(abstractSecret).ToArray();
        return [];
    }

    public void Clear()
    {
        _initialHandshakeData.Clear();
        _handshakeData.Clear();
        _applicationHandshakeData.Clear();
    }

    public void Dispose()
    {
        _initialHandshakeData.Dispose();
        _handshakeData.Dispose();
        _applicationHandshakeData.Dispose();
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "m_data")]
    public static extern ref byte[] ReadValue(AbstractTlsSecret secret);

    internal void OfferHandshakeInput(byte[] buffer, int startIndex, int length)
    {
        TlsServerProtocolAccessor.ProcessRecord(this, ContentType.handshake, buffer, startIndex, length);
    }
}

internal static class TlsServerProtocolAccessor
{
    // Bind to the private instance method "ComputeSecret"
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ProcessRecord")]
    public static extern void ProcessRecord(TlsProtocol instance, short protocol, byte[] buf, int off, int len);
}