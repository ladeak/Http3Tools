using System.Numerics;
using System.Security.Cryptography.X509Certificates;
using CHttpServer.Quic.Data;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;

namespace CHttpServer.Quic.Crypto;

internal sealed class QuicTlsServer(
    BcTlsCrypto crypto,
    X509Certificate2 certificate,
    TransportParameters serverParameters) : DefaultTlsServer(crypto)
{
    private TlsServerContext? _context;
    private readonly X509Certificate2 _certificate = certificate;
    public readonly TransportParameters _serverTransportParameters = serverParameters;
    public TransportParameters ClientTransportParameters { get; } = new();

    public override void Init(TlsServerContext context)
    {
        base.Init(context);
        _context = context;
    }


    public TlsServerContext? Context => _context;

    protected override IList<ProtocolName> GetProtocolNames() => [ProtocolName.Http_3];

    public override TlsCredentials GetCredentials()
    {
        (var publicCert, var key) = GetCertificate();
        ArgumentNullException.ThrowIfNull(_context);
        var algorithm = key switch
        {
            RsaKeyParameters _ => SignatureAlgorithm.rsa,
            ECPrivateKeyParameters _ => SignatureAlgorithm.ecdsa,
            Ed25519PrivateKeyParameters _ => SignatureAlgorithm.ed25519,
            Ed448PrivateKeyParameters _ => SignatureAlgorithm.ed448,
            _ => throw new NotSupportedException()
        };

        SignatureAndHashAlgorithm sigAlg = SignatureAndHashAlgorithm.GetInstance(
            Org.BouncyCastle.Tls.HashAlgorithm.sha256,
            algorithm);

        return new BcDefaultTlsCredentialedSigner(
            new TlsCryptoParameters(m_context),
            crypto,
            key,
            publicCert,
            sigAlg);
    }

    public override void NotifyHandshakeComplete()
    {
        base.NotifyHandshakeComplete();

        SecurityParameters secParams = _context.SecurityParameters;

        // Extract client_application_traffic_secret_0 bytes
        TlsSecret clientSecretObj = secParams.TrafficSecretClient;
        byte[] clientAppTrafficSecret0 = clientSecretObj.Extract();

        // Extract server_application_traffic_secret_0 bytes
        byte[] serverAppTrafficSecret0 = secParams.TrafficSecretServer.Extract();
    }

    public override ProtocolVersion GetServerVersion() => ProtocolVersion.TLSv13;

    public override int[] GetCipherSuites() => base.GetCipherSuites();

    public override void ProcessClientExtensions(IDictionary<int, byte[]> clientExtensions)
    {
        base.ProcessClientExtensions(clientExtensions);
        if (!clientExtensions.TryGetValue(0x39, out byte[]? clientQuicParams))
            throw new TlsFatalAlert(AlertDescription.missing_extension);
        ProcessTransportParameters(clientQuicParams);
    }

    internal void ProcessTransportParameters(byte[] clientQuicParams)
    {
        //Transport Parameter {
        //    Transport Parameter ID(i),
        //    Transport Parameter Length(i),
        //    Transport Parameter Value(..),
        //}

        TransportParameters clientParameters = ClientTransportParameters;
        Span<byte> buffer = clientQuicParams;
        while (!buffer.IsEmpty)
        {
            if (!VariableLenghtIntegerDecoder.TryRead(buffer, out var parameterId, out var consumedIdBytes))
                ThrowInvalidParameter();

            if (!VariableLenghtIntegerDecoder.TryRead(buffer[consumedIdBytes..], out var parameterLength, out var consumedLengthBytes) || parameterLength > (uint)buffer.Length)
                ThrowInvalidParameter();
            ulong parameterValue;
            int bytesConsumed;
            switch (parameterId)
            {
                case 1:
                    if (!VariableLenghtIntegerDecoder.TryRead(buffer[(consumedIdBytes + consumedLengthBytes)..], out parameterValue, out bytesConsumed) || (uint)bytesConsumed != parameterLength)
                        ThrowInvalidParameter();
                    clientParameters.MaxIdleTimeoutMs = checked(parameterValue);
                    break;
                case 3:
                    if (!VariableLenghtIntegerDecoder.TryRead(buffer[(consumedIdBytes + consumedLengthBytes)..], out parameterValue, out bytesConsumed) || (uint)bytesConsumed != parameterLength || parameterValue < 1200)
                        ThrowInvalidParameter();
                    clientParameters.MaxUpdPayloadSize = checked((int)parameterValue);
                    break;
                case 4:
                    if (!VariableLenghtIntegerDecoder.TryRead(buffer[(consumedIdBytes + consumedLengthBytes)..], out parameterValue, out bytesConsumed) || (uint)bytesConsumed != parameterLength)
                        ThrowInvalidParameter();
                    clientParameters.InitialMaxData = parameterValue;
                    break;
                case 5:
                    if (!VariableLenghtIntegerDecoder.TryRead(buffer[(consumedIdBytes + consumedLengthBytes)..], out parameterValue, out bytesConsumed) || (uint)bytesConsumed != parameterLength)
                        ThrowInvalidParameter();
                    clientParameters.InitialMaxStreamDataBidiLocal = checked((int)parameterValue);
                    break;
                case 6:
                    if (!VariableLenghtIntegerDecoder.TryRead(buffer[(consumedIdBytes + consumedLengthBytes)..], out parameterValue, out bytesConsumed) || (uint)bytesConsumed != parameterLength)
                        ThrowInvalidParameter();
                    clientParameters.InitialMaxStreamDataBidiRemote = checked((int)parameterValue);
                    break;
                case 7:
                    if (!VariableLenghtIntegerDecoder.TryRead(buffer[(consumedIdBytes + consumedLengthBytes)..], out parameterValue, out bytesConsumed) || (uint)bytesConsumed != parameterLength)
                        ThrowInvalidParameter();
                    clientParameters.InitialMaxStreamDataUni = checked((int)parameterValue);
                    break;
                case 8:
                    if (!VariableLenghtIntegerDecoder.TryRead(buffer[(consumedIdBytes + consumedLengthBytes)..], out parameterValue, out bytesConsumed) || (uint)bytesConsumed != parameterLength)
                        ThrowInvalidParameter();
                    clientParameters.InitialMaxStreamsBidi = checked((int)parameterValue);
                    break;
                case 9:
                    if (!VariableLenghtIntegerDecoder.TryRead(buffer[(consumedIdBytes + consumedLengthBytes)..], out parameterValue, out bytesConsumed) || (uint)bytesConsumed != parameterLength)
                        ThrowInvalidParameter();
                    clientParameters.InitialMaxStreamsUni = checked((int)parameterValue);
                    break;
                case 10:
                    if (!VariableLenghtIntegerDecoder.TryRead(buffer[(consumedIdBytes + consumedLengthBytes)..], out parameterValue, out bytesConsumed) || (uint)bytesConsumed != parameterLength || parameterValue > 20)
                        ThrowInvalidParameter();
                    clientParameters.AckDelayExponent = checked((int)parameterValue);
                    break;
                case 11:
                    if (!VariableLenghtIntegerDecoder.TryRead(buffer[(consumedIdBytes + consumedLengthBytes)..], out parameterValue, out bytesConsumed) || (uint)bytesConsumed != parameterLength || parameterValue > 16384)
                        ThrowInvalidParameter();
                    clientParameters.MaxAckDelayMs = checked((int)parameterValue);
                    break;
                case 12:
                    clientParameters.DisableActiveMigration = true;
                    break;
                case 14:
                    if (!VariableLenghtIntegerDecoder.TryRead(buffer[(consumedIdBytes + consumedLengthBytes)..], out parameterValue, out bytesConsumed) || (uint)bytesConsumed != parameterLength)
                        ThrowInvalidParameter();
                    clientParameters.ActiveConnectionIdLimit = checked((int)parameterValue);
                    break;
                case 15:
                    clientParameters.InitialSourceConnectionId = buffer.Slice(consumedIdBytes + consumedLengthBytes, (int)parameterLength).ToArray();
                    break;

                case 0:
                case 2:
                case 13:
                case 16:
                    ThrowInvalidParameter();
                    break;
            }
            buffer = buffer[(consumedIdBytes + consumedLengthBytes + (int)parameterLength)..];
        }
    }

    public override IDictionary<int, byte[]> GetServerExtensions()
    {
        IDictionary<int, byte[]> serverExtensions = base.GetServerExtensions() ?? new Dictionary<int, byte[]>();

        // 1. Serialize your server's QUIC Transport Parameters to a byte array
        byte[] serverQuicParams = BuildServerTransportParameters();

        // 2. Attach extension 0x0039 to EncryptedExtensions
        serverExtensions[0x39] = serverQuicParams;

        return serverExtensions;
    }

    internal byte[] BuildServerTransportParameters()
    {
        int size = 0;
        size += GetLengthInteger(1, _serverTransportParameters.MaxIdleTimeoutMs);
        size += GetLengthInteger(3, _serverTransportParameters.MaxUpdPayloadSize);
        size += GetLengthInteger(4, _serverTransportParameters.InitialMaxData);
        size += GetLengthInteger(5, _serverTransportParameters.InitialMaxStreamDataBidiLocal);
        size += GetLengthInteger(6, _serverTransportParameters.InitialMaxStreamDataBidiRemote);
        size += GetLengthInteger(7, _serverTransportParameters.InitialMaxStreamDataUni);
        size += GetLengthInteger(8, _serverTransportParameters.InitialMaxStreamsBidi);
        size += GetLengthInteger(9, _serverTransportParameters.InitialMaxStreamsUni);
        size += GetLengthInteger(10, _serverTransportParameters.AckDelayExponent);
        size += GetLengthInteger(11, _serverTransportParameters.MaxAckDelayMs);
        if (_serverTransportParameters.DisableActiveMigration)
            size += 2;
        size += GetLengthInteger(14, _serverTransportParameters.ActiveConnectionIdLimit);
        if (_serverTransportParameters.InitialSourceConnectionId != null)
            size += GetLength(15, _serverTransportParameters.InitialSourceConnectionId);
        if (_serverTransportParameters.StatelessResetToken != null)
            size += GetLength(2, _serverTransportParameters.StatelessResetToken);
        if (_serverTransportParameters.PreferredAddress != null)
            size += GetLength(13, _serverTransportParameters.PreferredAddress);
        if (_serverTransportParameters.RetrySourceConnectionId != null)
            size += GetLength(17, _serverTransportParameters.RetrySourceConnectionId);
        if (!_serverTransportParameters.OriginalDestinationConnectionId.IsEmpty)
            size += GetLength(0, _serverTransportParameters.OriginalDestinationConnectionId.Span);

        var data = new byte[size];
        var buffer = data.AsSpan();
        WriteInteger(ref buffer, 1, _serverTransportParameters.MaxIdleTimeoutMs);
        WriteInteger(ref buffer, 3, _serverTransportParameters.MaxUpdPayloadSize);
        WriteInteger(ref buffer, 4, _serverTransportParameters.InitialMaxData);
        WriteInteger(ref buffer, 5, _serverTransportParameters.InitialMaxStreamDataBidiLocal);
        WriteInteger(ref buffer, 6, _serverTransportParameters.InitialMaxStreamDataBidiRemote);
        WriteInteger(ref buffer, 7, _serverTransportParameters.InitialMaxStreamDataUni);
        WriteInteger(ref buffer, 8, _serverTransportParameters.InitialMaxStreamsBidi);
        WriteInteger(ref buffer, 9, _serverTransportParameters.InitialMaxStreamsUni);
        WriteInteger(ref buffer, 10, _serverTransportParameters.AckDelayExponent);
        WriteInteger(ref buffer, 11, _serverTransportParameters.MaxAckDelayMs);
        if (_serverTransportParameters.DisableActiveMigration)
        {
            VariableLenghtIntegerDecoder.TryWrite(buffer, 12, out var writtenCount);
            buffer = buffer[writtenCount..];
            VariableLenghtIntegerDecoder.TryWrite(buffer, 0, out writtenCount);
            buffer = buffer[writtenCount..];
        }
        WriteInteger(ref buffer, 14, _serverTransportParameters.ActiveConnectionIdLimit);
        if (_serverTransportParameters.InitialSourceConnectionId != null)
            WriteBuffer(ref buffer, 15, _serverTransportParameters.InitialSourceConnectionId);
        if (_serverTransportParameters.StatelessResetToken != null)
            WriteBuffer(ref buffer, 2, _serverTransportParameters.StatelessResetToken);
        if (_serverTransportParameters.PreferredAddress != null)
            WriteBuffer(ref buffer, 13, _serverTransportParameters.PreferredAddress);
        if (_serverTransportParameters.RetrySourceConnectionId != null)
            WriteBuffer(ref buffer, 16, _serverTransportParameters.RetrySourceConnectionId);
        if (!_serverTransportParameters.OriginalDestinationConnectionId.IsEmpty)
            WriteBuffer(ref buffer, 0, _serverTransportParameters.OriginalDestinationConnectionId.Span);

        void WriteBuffer(ref Span<byte> buffer, int paramterId, ReadOnlySpan<byte> data)
        {
            VariableLenghtIntegerDecoder.TryWrite(buffer, paramterId, out var writtenCount);
            buffer = buffer[writtenCount..];
            VariableLenghtIntegerDecoder.TryWrite(buffer, data.Length, out writtenCount);
            buffer = buffer[writtenCount..];
            data.CopyTo(buffer);
            buffer = buffer[data.Length..];
        }

        void WriteInteger<T>(ref Span<byte> buffer, int paramterId, T value) where T : IBinaryInteger<T>
        {
            VariableLenghtIntegerDecoder.TryWrite(buffer, paramterId, out var writtenCount);
            buffer = buffer[writtenCount..];
            VariableLenghtIntegerDecoder.TryWrite(buffer, VariableLenghtIntegerDecoder.GetLength(value), out writtenCount);
            buffer = buffer[writtenCount..];
            VariableLenghtIntegerDecoder.TryWrite(buffer, value, out writtenCount);
            buffer = buffer[writtenCount..];
        }

        int GetLength(int paramterId, ReadOnlySpan<byte> data) =>
            1 + data.Length + VariableLenghtIntegerDecoder.GetLength(data.Length);

        int GetLengthInteger<T>(int paramterId, T value) where T : IBinaryInteger<T> =>
            1 + VariableLenghtIntegerDecoder.GetLength(VariableLenghtIntegerDecoder.GetLength(value)) + VariableLenghtIntegerDecoder.GetLength(value);
        return data;
    }

    private (Certificate, AsymmetricKeyParameter) GetCertificate()
    {
        byte[] pfxBytes = _certificate.Export(X509ContentType.Pkcs12, string.Empty);
        var store = new Pkcs12StoreBuilder().Build();
        store.Load(new MemoryStream(pfxBytes), []);

        var alias = store.Aliases.Single();
        AsymmetricKeyParameter privateKey = store.GetKey(alias).Key;
        TlsCertificate tlsCertEntry = base.Crypto.CreateCertificate(_certificate.RawData);
        var tlsCert = new Certificate([], [new CertificateEntry(tlsCertEntry, null)]);

        return (tlsCert, privateKey);
    }

    private static void ThrowInvalidParameter() => throw new InvalidOperationException("Invalid transport parameter");
}
