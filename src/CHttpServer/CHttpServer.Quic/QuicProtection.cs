using System.Security.Cryptography;

namespace CHttpServer.Quic;

internal static class QuicProtection
{
    internal static void CalculateHeaderProtectionMask(ReadOnlyMemory<byte> dcid, ReadOnlySpan<byte> label, Span<byte> clientServerInitialSecret)
    {
        // Header protection removed
        ReadOnlySpan<byte> salt = [0x38, 0x76, 0x2c, 0xf7, 0xf5, 0x59, 0x34, 0xb3, 0x4d, 0x17, 0x9a, 0xe6, 0xa4, 0xc8, 0x0c, 0xad, 0xcc, 0xbb, 0x7f, 0x0a];
        Span<byte> initialSecret = stackalloc byte[32];
        int prkLength = HKDF.Extract(HashAlgorithmName.SHA256, dcid.Span, salt, initialSecret);

        HKDF.Expand(HashAlgorithmName.SHA256, initialSecret, clientServerInitialSecret, label);
    }

    internal static void GetPacketProtectionIV(ReadOnlySpan<byte> clientServerInitialSecret, Span<byte> packetKey, Span<byte> ivPacketProtection)
    {
        ReadOnlySpan<byte> quicKeyLabel = [0x00, 0x10, 0x0e, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x71, 0x75, 0x69, 0x63, 0x20, 0x6b, 0x65, 0x79, 0x00];
        HKDF.Expand(HashAlgorithmName.SHA256, clientServerInitialSecret, packetKey, quicKeyLabel);

        ReadOnlySpan<byte> quicIVLabel = [0x00, 0x0c, 0x0d, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x71, 0x75, 0x69, 0x63, 0x20, 0x69, 0x76, 0x00];
        HKDF.Expand(HashAlgorithmName.SHA256, clientServerInitialSecret, ivPacketProtection, quicIVLabel);
    }

    internal static void GenerateAesHpMask(ReadOnlySpan<byte> clientServerInitialSecret, ReadOnlySpan<byte> sample, Span<byte> maskOutput)
    {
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