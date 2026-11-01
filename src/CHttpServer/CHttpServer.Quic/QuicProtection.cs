using System.Diagnostics.Metrics;
using System.Net.Security;
using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Modes;

namespace CHttpServer.Quic;

internal static class QuicProtection
{
    internal static void CalculateHeaderProtectionMask(ReadOnlySpan<byte> dcid, ReadOnlySpan<byte> label, Span<byte> clientServerInitialSecret)
    {
        ReadOnlySpan<byte> salt = [0x38, 0x76, 0x2c, 0xf7, 0xf5, 0x59, 0x34, 0xb3, 0x4d, 0x17, 0x9a, 0xe6, 0xa4, 0xc8, 0x0c, 0xad, 0xcc, 0xbb, 0x7f, 0x0a];
        Span<byte> initialSecret = stackalloc byte[32];
        int prkLength = HKDF.Extract(HashAlgorithmName.SHA256, dcid, salt, initialSecret);

        HKDF.Expand(HashAlgorithmName.SHA256, initialSecret, clientServerInitialSecret, label);
    }

    internal static void GetPacketProtectionIV(ReadOnlySpan<byte> clientServerInitialSecret, Span<byte> packetKey, Span<byte> ivPacketProtection)
    {
        ReadOnlySpan<byte> quicKeyLabel = [0x00, 0x10, 0x0e, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x71, 0x75, 0x69, 0x63, 0x20, 0x6b, 0x65, 0x79, 0x00];
        HKDF.Expand(HashAlgorithmName.SHA256, clientServerInitialSecret, packetKey, quicKeyLabel);

        ReadOnlySpan<byte> quicIVLabel = [0x00, 0x0c, 0x0d, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x71, 0x75, 0x69, 0x63, 0x20, 0x69, 0x76, 0x00];
        HKDF.Expand(HashAlgorithmName.SHA256, clientServerInitialSecret, ivPacketProtection, quicIVLabel);
    }

    internal static void GetPacketProtectionIV384(ReadOnlySpan<byte> clientServerInitialSecret, Span<byte> packetKey, Span<byte> ivPacketProtection)
    {
        ReadOnlySpan<byte> quicKeyLabel = [0x00, 0x20, 0x0e, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x71, 0x75, 0x69, 0x63, 0x20, 0x6b, 0x65, 0x79, 0x00];
        HKDF.Expand(HashAlgorithmName.SHA384, clientServerInitialSecret, packetKey, quicKeyLabel);

        ReadOnlySpan<byte> quicIVLabel = [0x00, 0x0c, 0x0d, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x71, 0x75, 0x69, 0x63, 0x20, 0x69, 0x76, 0x00];
        HKDF.Expand(HashAlgorithmName.SHA384, clientServerInitialSecret, ivPacketProtection, quicIVLabel);
    }


    internal static void GenerateHpMask(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> sample, TlsCipherSuite cipherSuite, Span<byte> maskOutput)
    {
        switch(cipherSuite)
        {
            case TlsCipherSuite.TLS_AES_128_GCM_SHA256:
                GenerateHpMask<TlsAes128GcmSha256>(secret, sample, maskOutput);
                break;
            case TlsCipherSuite.TLS_AES_256_GCM_SHA384:
                GenerateHpMask<TlsAes256GcmSha384>(secret, sample, maskOutput);
                break;
            case TlsCipherSuite.TLS_CHACHA20_POLY1305_SHA256:
                throw new PlatformNotSupportedException();
        }
    }

    internal static void GenerateHpMask<TCipherSuite>(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> sample, Span<byte> maskOutput)
       where TCipherSuite : IHpMaskGenerator
    {
        TCipherSuite.GenerateHpMask(secret, sample, maskOutput);
    }
}
internal interface IHpMaskGenerator
{
    public static abstract void GenerateHpMask(ReadOnlySpan<byte> clientServerInitialSecret, ReadOnlySpan<byte> sample, Span<byte> maskOutput);
}

internal sealed class TlsAes256GcmSha384 : IHpMaskGenerator
{
    public static void GenerateHpMask(ReadOnlySpan<byte> clientServerInitialSecret, ReadOnlySpan<byte> sample, Span<byte> maskOutput)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maskOutput.Length, 32);
        ReadOnlySpan<byte> quicHpLabel = [0x00, 0x20, 0x0d, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x71, 0x75, 0x69, 0x63, 0x20, 0x68, 0x70, 0x00];
        Span<byte> hpKey = stackalloc byte[32];
        HKDF.Expand(HashAlgorithmName.SHA384, clientServerInitialSecret, hpKey, quicHpLabel);
        using var aes = Aes.Create();
        aes.SetKey(hpKey);
        aes.BlockSize = 128;
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        aes.EncryptEcb(sample, maskOutput, PaddingMode.None);
    }
}

internal sealed class TlsAes128GcmSha256 : IHpMaskGenerator
{
    public static void GenerateHpMask(ReadOnlySpan<byte> clientServerInitialSecret, ReadOnlySpan<byte> sample, Span<byte> maskOutput)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maskOutput.Length, 16);
        ReadOnlySpan<byte> quicHpLabel = [0x00, 0x10, 0x0d, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x71, 0x75, 0x69, 0x63, 0x20, 0x68, 0x70, 0x00];
        Span<byte> hpKey = stackalloc byte[16];
        HKDF.Expand(HashAlgorithmName.SHA256, clientServerInitialSecret, hpKey, quicHpLabel);
        using var aes = Aes.Create();
        aes.SetKey(hpKey);
        aes.BlockSize = 128;
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        aes.EncryptEcb(sample, maskOutput, PaddingMode.None);
    }
}
