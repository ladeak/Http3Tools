namespace CHttpServer.Quic;

internal sealed class TransportParameters
{
    /// <summary>
    /// /// This parameter is the value of the Destination Connection ID field from the first Initial packet sent by the client; see Section 7.3. This transport parameter is only sent by a server.
    /// /// </summary>
    public ReadOnlyMemory<byte> OriginalDestinationConnectionId { get; set; }

    /// <summary>
    /// The maximum idle timeout is a value in milliseconds that is encoded as an integer; see (Section 10.1). Idle timeout is disabled when both endpoints omit this transport parameter or specify a value of 0.
    /// </summary>
    public ulong MaxIdleTimeoutMs { get; set; }

    /// <summary>
    /// A stateless reset token is used in verifying a stateless reset; see Section 10.3. This parameter is a sequence of 16 bytes. This transport parameter MUST NOT be sent by a client but MAY be sent by a server. A server that does not send this transport parameter cannot use stateless reset (Section 10.3) for the connection ID negotiated during the handshake.
    /// </summary>
    public byte[]? StatelessResetToken { get; set; }

    /// <summary>
    /// The maximum UDP payload size parameter is an integer value that limits the size of UDP payloads that the endpoint is willing to receive. UDP datagrams with payloads larger than this limit are not likely to be processed by the receiver.
    /// </summary>
    public int MaxUpdPayloadSize { get; set; } = 65527;

    /// <summary>
    /// The initial maximum data parameter is an integer value that contains the initial value for the maximum amount of data that can be sent on the connection. This is equivalent to sending a MAX_DATA (Section 19.9) for the connection immediately after completing the handshake.
    /// </summary>
    public int InitialMaxData { get; set; }

    /// <summary>
    /// This parameter is an integer value specifying the initial flow control limit for locally initiated bidirectional streams. This limit applies to newly created bidirectional streams opened by the endpoint that sends the transport parameter. In client transport parameters, this applies to streams with an identifier with the least significant two bits set to 0x00; in server transport parameters, this applies to streams with the least significant two bits set to 0x01.
    /// </summary>
    public int InitialMaxStreamDataBidiLocal { get; set; }

    /// <summary>
    /// This parameter is an integer value specifying the initial flow control limit for peer-initiated bidirectional streams. This limit applies to newly created bidirectional streams opened by the endpoint that receives the transport parameter. In client transport parameters, this applies to streams with an identifier with the least significant two bits set to 0x01; in server transport parameters, this applies to streams with the least significant two bits set to 0x00.
    /// </summary>
    public int InitialMaxStreamDataBidiRemote { get; set; }

    /// <summary>
    /// This parameter is an integer value specifying the initial flow control limit for unidirectional streams. This limit applies to newly created unidirectional streams opened by the endpoint that receives the transport parameter. In client transport parameters, this applies to streams with an identifier with the least significant two bits set to 0x03; in server transport parameters, this applies to streams with the least significant two bits set to 0x02.
    /// </summary>
    public int InitialMaxStreamDataUni { get; set; }

    /// <summary>
    /// The initial maximum bidirectional streams parameter is an integer value that contains the initial maximum number of bidirectional streams the endpoint that receives this transport parameter is permitted to initiate. If this parameter is absent or zero, the peer cannot open bidirectional streams until a MAX_STREAMS frame is sent. Setting this parameter is equivalent to sending a MAX_STREAMS (Section 19.11) of the corresponding type with the same value.
    /// </summary>
    public int InitialMaxStreamsBidi { get; set; }

    /// <summary>
    /// The initial maximum unidirectional streams parameter is an integer value that contains the initial maximum number of unidirectional streams the endpoint that receives this transport parameter is permitted to initiate. If this parameter is absent or zero, the peer cannot open unidirectional streams until a MAX_STREAMS frame is sent. Setting this parameter is equivalent to sending a MAX_STREAMS (Section 19.11) of the corresponding type with the same value.
    /// </summary>
    public int InitialMaxStreamsUni { get; set; }

    /// <summary>
    /// The acknowledgment delay exponent is an integer value indicating an exponent used to decode the ACK Delay field in the ACK frame (Section 19.3). If this value is absent, a default value of 3 is assumed (indicating a multiplier of 8). Values above 20 are invalid.
    /// </summary>
    public int AckDelayExponent { get; set; } = 3;

    /// <summary>
    /// The maximum acknowledgment delay is an integer value indicating the maximum amount of time in milliseconds by which the endpoint will delay sending acknowledgments. This value SHOULD include the receiver's expected delays in alarms firing. For example, if a receiver sets a timer for 5ms and alarms commonly fire up to 1ms late, then it should send a max_ack_delay of 6ms. If this value is absent, a default of 25 milliseconds is assumed. Values of 214 or greater are invalid.
    /// </summary>
    public int MaxAckDelayMs { get; set; } = 25;

    /// <summary>
    /// The disable active migration transport parameter is included if the endpoint does not support active connection migration (Section 9) on the address being used during the handshake. An endpoint that receives this transport parameter MUST NOT use a new local address when sending to the address that the peer used during the handshake. This transport parameter does not prohibit connection migration after a client has acted on a preferred_address transport parameter. This parameter is a zero-length value.
    /// </summary>
    public bool DisableActiveMigration { get; set; }

    /// <summary>
    /// The server's preferred address is used to effect a change in server address at the end of the handshake, as described in Section 9.6. This transport parameter is only sent by a server. Servers MAY choose to only send a preferred address of one address family by sending an all-zero address and port (0.0.0.0:0 or [::]:0) for the other family. IP addresses are encoded in network byte order.
    /// Preferred Address {
    ///   IPv4 Address(32),
    ///   IPv4 Port(16),
    ///   IPv6 Address(128),
    ///   IPv6 Port(16),
    ///   Connection ID Length(8),
    ///   Connection ID(..),
    ///   Stateless Reset Token(128),
    /// }
    /// </summary>
    public byte[]? PreferredAddress { get; set; }

    /// <summary>
    /// This is an integer value specifying the maximum number of connection IDs from the peer that an endpoint is willing to store. This value includes the connection ID received during the handshake, that received in the preferred_address transport parameter, and those received in NEW_CONNECTION_ID frames. The value of the active_connection_id_limit parameter MUST be at least 2. An endpoint that receives a value less than 2 MUST close the connection with an error of type TRANSPORT_PARAMETER_ERROR. If this transport parameter is absent, a default of 2 is assumed. If an endpoint issues a zero-length connection ID, it will never send a NEW_CONNECTION_ID frame and therefore ignores the active_connection_id_limit value received from its peer.
    /// </summary>
    public int ActiveConnectionIdLimit { get; set; } = 2;

    /// <summary>
    /// This is the value that the endpoint included in the Source Connection ID field of the first Initial packet it sends for the connection
    /// </summary>
    public byte[]? InitialSourceConnectionId { get; set; }

    /// <summary>
    /// This is the value that the server included in the Source Connection ID field of a Retry packet; see Section 7.3. This transport parameter is only sent by a server.
    /// </summary>
    public byte[]? RetrySourceConnectionId { get; set; }
}
