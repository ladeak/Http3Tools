using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Quic;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.ConstrainedExecution;
using System.Runtime.Intrinsics.X86;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Org.BouncyCastle.Ocsp;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Utilities.Collections;
using Xunit;
using static System.Runtime.InteropServices.JavaScript.JSType;
using static Xunit.MicrosoftTestingPlatform.TestConfig;

namespace CHttpServer.Quic.Tests;

[SupportedOSPlatform("windows")]
[SupportedOSPlatform("linux")]
public class IntegrationTests
{
    [Fact]
    public async Task InitializePacketAsClient()
    {
        CancellationTokenSource stop = new();
        var quicServer = new CHttpServer.Quic.QuicListener(new() { Endpoint = new IPEndPoint(IPAddress.Any, 5701), Backlog = 100 });
        var listening = Task.Run(() => quicServer.ListenAsync(stop.Token));
        await Task.Delay(1000);
        var clientConnection = await System.Net.Quic.QuicConnection.ConnectAsync(new QuicClientConnectionOptions()
        {
            RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 5701),
            DefaultCloseErrorCode = 0x0100,
            DefaultStreamErrorCode = 0x010C,
            MaxInboundUnidirectionalStreams = 1,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions() { RemoteCertificateValidationCallback = (_, _, _, _) => true, ApplicationProtocols = [new SslApplicationProtocol("h3"u8.ToArray())] },
            IdleTimeout = Debugger.IsAttached ? TimeSpan.MaxValue : TimeSpan.Zero,
            MaxInboundBidirectionalStreams = 10,
            HandshakeTimeout = Debugger.IsAttached ? TimeSpan.FromMinutes(5) : TimeSpan.Zero,
        }, TestContext.Current.CancellationToken);

        stop.CancelAfter(30_000);
        await listening;
    }

    [Fact]
    public async Task ManualTest()
    {
        CancellationTokenSource stop = new();
        var quicServer = new CHttpServer.Quic.QuicListener(new() { Endpoint = new IPEndPoint(IPAddress.Any, 7297), Backlog = 1, Certificate = X509CertificateLoader.LoadPkcs12FromFile("testCertECDSA.pfx", "testPassword", X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet) });
        var listening = Task.Run(() => quicServer.ListenAsync(stop.Token));
        stop.CancelAfter(60_000);
        await listening;

        //msedge --user-data-dir=/tmp/chrome-profile --origin-to-force-quic-on=127.0.0.1:7297 https://127.0.0.1:7297

        //msedge --user-data-dir=/tmp/chrome-profile --origin-to-force-quic-on=127.0.0.1:7297 https://127.0.0.1:7297

    }

    [Fact]
    public async Task Rfc9001Sample_WithSocket()
    {
        CancellationTokenSource cts = new();
        var quicServer = new CHttpServer.Quic.QuicListener(new() { Endpoint = new IPEndPoint(IPAddress.Any, 7297), Backlog = 1 });
        var server = quicServer.ListenAsync(cts.Token);
        Socket clientSocket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        clientSocket.Bind(new IPEndPoint(IPAddress.Any, 7298));
        var received = new byte[QuicListener.MaxUpdMessageSize];
        await clientSocket.SendToAsync(InitializationTests.SampleInput, SocketFlags.None, new IPEndPoint(IPAddress.Loopback, 7297));

        var message1Length = await clientSocket.ReceiveAsync(received, SocketFlags.None);
        Assert.Equal(12, received.AsSpan(0, message1Length)[0] >> 4); // Initial packet

        var message2Length = await clientSocket.ReceiveAsync(received, SocketFlags.None);
        Assert.Equal(14, received.AsSpan(0, message1Length)[0] >> 4); // Handshake packet

        cts.Cancel();
        await server;
    }
}