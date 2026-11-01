using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Security;
using System.Reflection.Emit;
using System.Security.Cryptography;
using CHttpServer.Quic.Data;
using CHttpServer.Quic.Packets;

namespace CHttpServer.Quic;

internal sealed class QuicPacketHeaderParser
{
    internal static InitialPacket ParseClientInitialPacket(QMemory packet)
    {
        ReadOnlySpan<byte> clientInLabel = [0x00, 0x20, 0x0f, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x63, 0x6c, 0x69, 0x65, 0x6e, 0x74, 0x20, 0x69, 0x6e, 0x00];
        return ParseInitialPacket(packet, clientInLabel);
    }

    ///Initial Packet
    ///{
    ///    Header Form (1) = 1,
    ///    Fixed Bit(1) = 1,
    ///    Long Packet Type(2) = 0,
    ///    Reserved Bits(2),
    ///    Packet Number Length(2),
    ///    Version (32),
    ///    Destination Connection ID Length(8),
    ///    Destination Connection ID(0..160),
    ///    Source Connection ID Length(8),
    ///    Source Connection ID(0..160),
    ///    Token Length(i),
    ///    Token(..),
    ///    Length(i),
    ///    Packet Number(8..32),
    ///    Packet Payload(8..),
    ///}
    internal static InitialPacket ParseInitialPacket(QMemory packet, ReadOnlySpan<byte> label)
    {
        // Initial packet's datagram size must be at least 1200 bytes.
        var buffer = packet.Span;
        if (buffer.Length < 1200)
            return new InitialPacket() { Raw = packet };
        uint version = BinaryPrimitives.ReadUInt32BigEndian(buffer[1..5]);
        Debug.Assert(1 == version);

        byte dcidLength = buffer[5];
        ReadOnlyMemory<byte> dcid = ReadOnlyMemory<byte>.Empty;
        int offset = 6;
        if (dcidLength > 0)
        {
            dcid = packet.Buffer.AsMemory(offset, dcidLength);
            offset += dcidLength;
        }
        byte scidLength = buffer[offset];
        offset++;
        ReadOnlyMemory<byte> scid = ReadOnlyMemory<byte>.Empty;
        if (scidLength > 0)
        {
            scid = packet.Buffer.AsMemory(offset, scidLength);
            offset += scidLength;
        }
        byte tokenLength = buffer[offset];
        offset++;
        ReadOnlySpan<byte> token = [];
        if (tokenLength > 0)
        {
            token = buffer.Slice(offset, tokenLength);
            offset += tokenLength;
        }
        if (!VariableLenghtIntegerDecoder.TryRead(buffer[offset..], out ulong length, out var packetLengthLength))
            throw new InvalidOperationException("Invalid length");

        var headerProtectionSampleOffset = offset + packetLengthLength + 4;
        var headerProtectionSample = buffer.Slice(headerProtectionSampleOffset, 16);

        Span<byte> clientInitialSecret = stackalloc byte[32];
        Span<byte> mask = stackalloc byte[16];
        QuicProtection.CalculateHeaderProtectionMask(dcid.Span, label, clientInitialSecret);
        QuicProtection.GenerateHpMask<TlsAes128GcmSha256>(clientInitialSecret, headerProtectionSample, mask);

        var unmaskedmaskHeader = mask[0] ^ buffer[0];

        // Write the unmasked value back
        buffer[0] = (byte)((buffer[0] & 0xF0) | (unmaskedmaskHeader & 0x0F));

        //int reservedBits = (unmaskedmaskHeader & 0b000_1100) >> 2;
        int packetNumberLength = (unmaskedmaskHeader & 0b000_0011) + 1;

        // Packet number decoding: 1-4 bytes.
        for (int i = 0; i < packetNumberLength; i++)
            buffer[offset + packetLengthLength + i] = (byte)(buffer[offset + packetLengthLength + i] ^ mask[i + 1]);
        ReadOnlySpan<byte> packetNumber = buffer.Slice(offset + packetLengthLength, packetNumberLength);

        // Packet protection
        Span<byte> packetKey = stackalloc byte[16];
        Span<byte> ivPacketProtection = stackalloc byte[12];
        QuicProtection.GetPacketProtectionIV(clientInitialSecret, packetKey, ivPacketProtection);

        // XOR last bytes of IV with packet number
        Span<byte> nonce = ivPacketProtection;
        for (int i = 0; i < packetNumberLength; i++)
            nonce[12 - packetNumberLength + i] ^= packetNumber[i];

        int packetPayloadStart = offset + packetLengthLength + packetNumberLength;
        int packetPayloadLength = checked((int)length) - packetNumberLength - 16;
        Span<byte> packetPayload = buffer.Slice(packetPayloadStart, packetPayloadLength);
        Span<byte> tag = buffer.Slice(offset + packetLengthLength + checked((int)length) - 16, 16);
        using var aesgcm = new AesGcm(packetKey, 16);
        aesgcm.Decrypt(nonce, packetPayload, tag, packetPayload, associatedData: buffer[0..(offset + packetLengthLength + packetNumberLength)]);
        return new InitialPacket()
        {
            DestinationConnectionId = dcid,
            SourceConnectionId = scid,
            PacketNumberRaw = packetNumber,
            PayloadOffset = packetPayloadStart,
            PayloadLength = packetPayloadLength,
            Raw = packet
        };
    }

    internal static uint ParsePacketNumber(ReadOnlySpan<byte> packetNumber)
    {
        Span<byte> buffer = stackalloc byte[4];
        packetNumber.CopyTo(buffer[(4 - packetNumber.Length)..]);
        return BinaryPrimitives.ReadUInt32BigEndian(buffer);
    }

    internal static ReadOnlySpan<byte> ParseDestinationConnectionId(QMemory packet)
    {
        var buffer = packet.Span;
        int destinationConnectionIdLength = buffer[5];
        return packet.Buffer.AsSpan(6, destinationConnectionIdLength);
    }

    internal static InitialPacket ParseInitialHeader(QMemory packet)
    {
        ReadOnlySpan<byte> clientInLabel = [0x00, 0x20, 0x0f, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x63, 0x6c, 0x69, 0x65, 0x6e, 0x74, 0x20, 0x69, 0x6e, 0x00];
        return ParseInitialHeader(packet, clientInLabel, ReadOnlySpan<byte>.Empty);
    }

    internal static InitialPacket ParseClientInitialHeader(QMemory packet, ReadOnlySpan<byte> initialDestinationConnectionId)
    {
        ReadOnlySpan<byte> clientInLabel = [0x00, 0x20, 0x0f, 0x74, 0x6c, 0x73, 0x31, 0x33, 0x20, 0x63, 0x6c, 0x69, 0x65, 0x6e, 0x74, 0x20, 0x69, 0x6e, 0x00];
        return ParseInitialHeader(packet, clientInLabel, initialDestinationConnectionId);
    }

    internal static InitialPacket ParseInitialHeader(QMemory packet, ReadOnlySpan<byte> label) => ParseInitialHeader(packet, label, ReadOnlySpan<byte>.Empty);

    internal static InitialPacket ParseInitialHeader(QMemory packet, ReadOnlySpan<byte> label, ReadOnlySpan<byte> initialDestinationConnectionId)
    {
        // Initial packet's datagram size must be at least 1200 bytes.
        var buffer = packet.Span;
        if (buffer.Length < 1200)
            return new InitialPacket() { Raw = packet };
        uint version = BinaryPrimitives.ReadUInt32BigEndian(buffer[1..5]);
        Debug.Assert(1 == version);

        byte dcidLength = buffer[5];
        ReadOnlyMemory<byte> dcid = ReadOnlyMemory<byte>.Empty;
        int offset = 6;
        if (dcidLength > 0)
        {
            dcid = packet.Buffer.AsMemory(offset, dcidLength);
            offset += dcidLength;
        }
        byte scidLength = buffer[offset];
        offset++;
        ReadOnlyMemory<byte> scid = ReadOnlyMemory<byte>.Empty;
        if (scidLength > 0)
        {
            scid = packet.Buffer.AsMemory(offset, scidLength);
            offset += scidLength;
        }
        byte tokenLength = buffer[offset];
        offset++;
        ReadOnlySpan<byte> token = [];
        if (tokenLength > 0)
        {
            token = buffer.Slice(offset, tokenLength);
            offset += tokenLength;
        }
        if (!VariableLenghtIntegerDecoder.TryRead(buffer[offset..], out ulong length, out var packetLengthLength))
            throw new InvalidOperationException("Invalid length");

        var headerProtectionSampleOffset = offset + packetLengthLength + 4;
        var headerProtectionSample = buffer.Slice(headerProtectionSampleOffset, 16);

        Span<byte> clientInitialSecret = stackalloc byte[32];
        Span<byte> mask = stackalloc byte[16];
        var initialKeyDcid = initialDestinationConnectionId.IsEmpty ? dcid.Span : initialDestinationConnectionId;
        QuicProtection.CalculateHeaderProtectionMask(initialKeyDcid, label, clientInitialSecret);
        QuicProtection.GenerateHpMask<TlsAes128GcmSha256>(clientInitialSecret, headerProtectionSample, mask);

        var unmaskedmaskHeader = mask[0] ^ buffer[0];

        // Write the unmasked value back
        buffer[0] = (byte)((buffer[0] & 0xF0) | (unmaskedmaskHeader & 0x0F));

        //int reservedBits = (unmaskedmaskHeader & 0b000_1100) >> 2;
        int packetNumberLength = (unmaskedmaskHeader & 0b000_0011) + 1;

        // Packet number decoding: 1-4 bytes.
        for (int i = 0; i < packetNumberLength; i++)
            buffer[offset + packetLengthLength + i] = (byte)(buffer[offset + packetLengthLength + i] ^ mask[i + 1]);
        ReadOnlySpan<byte> packetNumber = buffer.Slice(offset + packetLengthLength, packetNumberLength);

        int packetPayloadStart = offset + packetLengthLength + packetNumberLength;
        int packetPayloadLength = checked((int)length) - packetNumberLength - 16;
        return new InitialPacket()
        {
            DestinationConnectionId = dcid,
            SourceConnectionId = scid,
            PacketNumberRaw = packetNumber,
            PayloadOffset = packetPayloadStart,
            PayloadLength = packetPayloadLength,
            Raw = packet,
            PacketNumberLength = packetNumberLength,
            InitialSecret = clientInitialSecret.ToArray()
        };
    }

    internal static InitialPacket DecryptInitialPayload(InitialPacket initialPacket)
    {
        // Packet protecion
        Span<byte> packetKey = stackalloc byte[16];
        Span<byte> ivPacketProtection = stackalloc byte[12];
        QuicProtection.GetPacketProtectionIV(initialPacket.InitialSecret.Span, packetKey, ivPacketProtection);

        // XOR last bytes of IV with packet number
        Span<byte> nonce = ivPacketProtection;
        for (int i = 0; i < initialPacket.PacketNumberLength; i++)
            nonce[12 - initialPacket.PacketNumberLength + i] ^= initialPacket.PacketNumberRaw[i];

        int packetPayloadStart = initialPacket.PayloadOffset;
        int packetPayloadLength = initialPacket.PayloadLength;
        Span<byte> packetPayload = initialPacket.Raw.Span.Slice(packetPayloadStart, packetPayloadLength);
        Span<byte> tag = initialPacket.Raw.Span.Slice(packetPayloadStart + packetPayloadLength, 16);
        using var aesgcm = new AesGcm(packetKey, 16);
        aesgcm.Decrypt(nonce, packetPayload, tag, packetPayload, associatedData: initialPacket.Raw.Span[0..initialPacket.PayloadOffset]);

        return initialPacket;
    }

    /// <summary>
    /// Handshake Packet {
    ///    Header Form(1) = 1,
    ///    Fixed Bit(1) = 1,
    ///    Long Packet Type(2) = 2,
    ///    Reserved Bits(2),
    ///    Packet Number Length(2),
    ///    Version (32),
    ///    Destination Connection ID Length(8),
    ///    Destination Connection ID(0..160),
    ///    Source Connection ID Length(8),
    ///    Source Connection ID(0..160),
    ///    Length (i),
    ///    Packet Number(8..32),
    ///    Packet Payload(8..),
    /// }
    /// </summary>
    /// <param name="packet"></param>
    /// <param name="label"></param>
    /// <returns></returns>
    /// <exception cref="InvalidOperationException"></exception>
    internal static ClientHandshakePacket ParseHandshakeHeader(QMemory packet, ReadOnlySpan<byte> handshakeSecret, TlsCipherSuite tlsCipherSuite)
    {
        // Initial packet's datagram size must be at least 1200 bytes.
        var buffer = packet.Span;
        uint version = BinaryPrimitives.ReadUInt32BigEndian(buffer[1..5]);
        Debug.Assert(1 == version);

        byte dcidLength = buffer[5];
        ReadOnlyMemory<byte> dcid = ReadOnlyMemory<byte>.Empty;
        int offset = 6;
        if (dcidLength > 0)
        {
            dcid = packet.Buffer.AsMemory(offset, dcidLength);
            offset += dcidLength;
        }
        byte scidLength = buffer[offset];
        offset++;
        ReadOnlyMemory<byte> scid = ReadOnlyMemory<byte>.Empty;
        if (scidLength > 0)
        {
            scid = packet.Buffer.AsMemory(offset, scidLength);
            offset += scidLength;
        }

        if (!VariableLenghtIntegerDecoder.TryRead(buffer[offset..], out ulong length, out var packetLengthLength))
            throw new InvalidOperationException("Invalid length");

        var headerProtectionSampleOffset = offset + packetLengthLength + 4;
        var headerProtectionSample = buffer.Slice(headerProtectionSampleOffset, 16);

        Span<byte> mask = stackalloc byte[32];
        QuicProtection.GenerateHpMask(handshakeSecret, headerProtectionSample, tlsCipherSuite, mask);

        var unmaskedmaskHeader = mask[0] ^ buffer[0];

        // Write the unmasked value back
        buffer[0] = (byte)((buffer[0] & 0xF0) | (unmaskedmaskHeader & 0x0F));

        //int reservedBits = (unmaskedmaskHeader & 0b000_1100) >> 2;
        int packetNumberLength = (unmaskedmaskHeader & 0b000_0011) + 1;

        // Packet number decoding: 1-4 bytes.
        for (int i = 0; i < packetNumberLength; i++)
            buffer[offset + packetLengthLength + i] = (byte)(buffer[offset + packetLengthLength + i] ^ mask[i + 1]);
        ReadOnlySpan<byte> packetNumber = buffer.Slice(offset + packetLengthLength, packetNumberLength);

        int packetPayloadStart = offset + packetLengthLength + packetNumberLength;
        int packetPayloadLength = checked((int)length) - packetNumberLength - 16;
        return new ClientHandshakePacket()
        {
            DestinationConnectionId = dcid,
            SourceConnectionId = scid,
            PacketNumberRaw = packetNumber,
            PayloadOffset = packetPayloadStart,
            PayloadLength = packetPayloadLength,
            Raw = packet,
            PacketNumberLength = packetNumberLength,
        };
    }

    internal static ClientHandshakePacket DecryptHandshakePayload(ClientHandshakePacket packet, ReadOnlySpan<byte> serverTrafficSecret, TlsCipherSuite cipherSuite)
    {
        // Packet protecion
        Span<byte> packetKey = stackalloc byte[cipherSuite == TlsCipherSuite.TLS_AES_256_GCM_SHA384 ? 32 : 16];
        Span<byte> ivPacketProtection = stackalloc byte[12];
        QuicProtection.GetPacketProtectionIV384(serverTrafficSecret, packetKey, ivPacketProtection);

        // XOR last bytes of IV with packet number
        Span<byte> nonce = ivPacketProtection;
        for (int i = 0; i < packet.PacketNumberLength; i++)
            nonce[12 - packet.PacketNumberLength + i] ^= packet.PacketNumberRaw[i];

        int packetPayloadStart = packet.PayloadOffset;
        int packetPayloadLength = packet.PayloadLength;
        Span<byte> packetPayload = packet.Raw.Span.Slice(packetPayloadStart, packetPayloadLength);
        Span<byte> tag = packet.Raw.Span.Slice(packetPayloadStart + packetPayloadLength, 16);
        using var aesgcm = new AesGcm(packetKey, 16);
        aesgcm.Decrypt(nonce, packetPayload, tag, packetPayload, associatedData: packet.Raw.Span[0..packet.PayloadOffset]);

        return packet;
    }
}
