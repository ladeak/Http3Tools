using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CHttp.Tests;
using HttpMessageSigner.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace CHttpExtension.Tests;

public class CHttpSignatureValidationTests
{
    private const int Port = 5201;

    [Fact]
    public async Task ECDsaTest()
    {
        using var host = HttpServer.CreateHostBuilder(null, HttpProtocols.Http2, port: Port, configureServices:
            services =>
            {
                services.AddSignatureGenerator(options =>
                {
                    options.Algorithm = "ecdsa-p384-sha384";
                    options.ContentDigestHashAlgorithm = HashAlgorithmName.SHA256;
                    options.Components.Add("content-digest");
                    options.KeyId = "ecdsa384.pfx";
                    options.SigningCertificate = X509CertificateLoader.LoadPkcs12FromFile("signature-ecdsa384.pfx", "testPassword", X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);
                });
            }, configureApp: app =>
            {
                app.UseSignatureGeneration();
                app.MapGet("/", async context => await context.Response.WriteAsync("test"));
            });
        await host.StartAsync(TestContext.Current.CancellationToken);

        var result = await CHttpSignatureEngine.ValidateResponseAsync(new ParsedHttpRequestBehavior(false, false, false, new(), System.Security.Authentication.SslProtocols.Tls13, 10000),
            new ParsedHttpRequestParameters("GET", "https://localhost:5201/", HttpVersion.Version20, [], string.Empty),
            new() { ClientCertificatePath = "signature-ecdsa384.pfx", ClientCertificateKeyPath = "testPassword" });

        Assert.Contains("Signature: VALID", result);
    }

    [Fact]
    public async Task Pem_ECDsaTest()
    {
        using var host = HttpServer.CreateHostBuilder(null, HttpProtocols.Http2, port: Port, configureServices:
            services =>
            {
                services.AddSignatureGenerator(options =>
                {
                    options.Algorithm = "ecdsa-p384-sha384";
                    options.ContentDigestHashAlgorithm = HashAlgorithmName.SHA256;
                    options.Components.Add("content-digest");
                    options.KeyId = "ecdsa384.pfx";
                    options.SigningCertificate = X509CertificateLoader.LoadPkcs12FromFile("signature-ecdsa384.pfx", "testPassword", X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);
                });
            }, configureApp: app =>
            {
                app.UseSignatureGeneration();
                app.MapGet("/", async context => await context.Response.WriteAsync("test"));
            });
        await host.StartAsync(TestContext.Current.CancellationToken);

        var result = await CHttpSignatureEngine.ValidateResponseAsync(new ParsedHttpRequestBehavior(false, false, false, new(), System.Security.Authentication.SslProtocols.Tls13, 10000),
            new ParsedHttpRequestParameters("GET", "https://localhost:5201/", HttpVersion.Version20, [], string.Empty),
            new() { ClientCertificatePath = "signature-ecdsa384.pem" });

        Assert.Contains("Signature: VALID", result);
    }

    [Fact]
    public async Task Advanced_ECDsaTest()
    {
        using var host = HttpServer.CreateHostBuilder(null, HttpProtocols.Http2, port: Port, configureServices:
            services =>
            {
                services.AddSignatureGenerator(x =>
                {
                    x.Algorithm = "ecdsa-p384-sha384";
                    x.Components = ["@method", "@path", "@authority", "@scheme", "@status", "Content-Digest"];
                    x.IncludeCreated = true;
                    x.ContentDigestHashAlgorithm = HashAlgorithmName.SHA256;
                    x.KeyId = "ecdsa384";
                    x.SigningCertificate = X509CertificateLoader.LoadPkcs12FromFile("signature-ecdsa384.pfx", "testPassword", X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);
                });
            }, configureApp: app =>
            {
                app.UseSignatureGeneration();
                app.MapGet("/", async context => await context.Response.WriteAsync("test"));
            });
        await host.StartAsync(TestContext.Current.CancellationToken);

        var result = await CHttpSignatureEngine.ValidateResponseAsync(new ParsedHttpRequestBehavior(false, false, false, new(), System.Security.Authentication.SslProtocols.Tls13, 10000),
            new ParsedHttpRequestParameters("GET", "https://localhost:5201/", HttpVersion.Version20, [], string.Empty),
            new() { ClientCertificatePath = "signature-ecdsa384.pfx", ClientCertificateKeyPath = "testPassword" });

        Assert.Contains("Signature: VALID", result);
    }

    [Fact]
    public async Task RsaTest()
    {
        using var host = HttpServer.CreateHostBuilder(null, HttpProtocols.Http2, port: Port, configureServices:
            services =>
            {
                services.AddSignatureGenerator(options =>
                {
                    options.Algorithm = "rsa-pss-sha512";
                    options.ContentDigestHashAlgorithm = HashAlgorithmName.SHA256;
                    options.Components.Add("content-digest");
                    options.KeyId = "rsa512.pfx";
                    options.SigningCertificate = X509CertificateLoader.LoadPkcs12FromFile("signature-rsa512.pfx", "testPassword", X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);
                });
            }, configureApp: app =>
            {
                app.UseSignatureGeneration();
                app.MapGet("/", async context => await context.Response.WriteAsync("test"));
            });
        await host.StartAsync(TestContext.Current.CancellationToken);

        var result = await CHttpSignatureEngine.ValidateResponseAsync(new ParsedHttpRequestBehavior(false, false, false, new(), System.Security.Authentication.SslProtocols.Tls13, 10000),
            new ParsedHttpRequestParameters("GET", "https://localhost:5201/", HttpVersion.Version20, [], string.Empty),
            new() { ClientCertificatePath = "signature-rsa512.pfx", ClientCertificateKeyPath = "testPassword" });

        Assert.Contains("Signature: VALID", result);
    }

    [Theory]
    [InlineData("sha256")]
    [InlineData("SHA-256")]
    [InlineData("SHa256")]
    public async Task TestSignatureGeneration_SHA256(string contentDigestHash)
    {
        string body = "Hello";
        List<string> headers = [
            "signature-input:s0=(\"content-digest\" \"@path\" \"@authority\");keyid=\"ecdsa384.pfx\";alg=\"ecdsa-p384-sha384\"",
            ];
        var result = await CHttpSignatureEngine.SignRequestAsync(new ParsedHttpRequestParameters("GET", "https://localhost:5201/", HttpVersion.Version20, headers, body),
            new() { ClientCertificatePath = "signature-ecdsa384.pfx", ClientCertificateKeyPath = "testPassword" }, contentDigestHash);

        Assert.StartsWith("Status: Done", result);
        Assert.Contains("signature:s0=:", result);
        Assert.Contains($"content-digest:sha-256=:{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(body)))}:", result);
        Assert.Contains("SignatureBase", result);
        Assert.Contains("\"@authority\": localhost:5201", result);
    }

    [Theory]
    [InlineData("sha512")]
    [InlineData("SHA-512")]
    [InlineData("SHa512")]
    public async Task TestSignatureGeneration_SHA512(string contentDigestHash)
    {
        string body = "Hello";
        List<string> headers = [
            "signature-input:s0=(\"content-digest\" );keyid=\"ecdsa384.pfx\";alg=\"ecdsa-p384-sha384\"",
            ];
        var result = await CHttpSignatureEngine.SignRequestAsync(new ParsedHttpRequestParameters("GET", "https://localhost:5201/", HttpVersion.Version20, headers, body),
            new() { ClientCertificatePath = "signature-ecdsa384.pfx", ClientCertificateKeyPath = "testPassword" }, contentDigestHash);

        Assert.StartsWith("Status: Done", result);
        Assert.Contains("signature:s0=:", result);
        Assert.Contains($"content-digest:sha-512=:{Convert.ToBase64String(SHA512.HashData(Encoding.UTF8.GetBytes(body)))}:", result);
        Assert.Contains("SignatureBase", result);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("SHA-2-512")]
    public async Task TestSignatureGeneration_InvalidInput(string contentDigestHash)
    {
        string body = "Hello";
        List<string> headers = [
            "signature-input:s0=(\"content-digest\" );keyid=\"ecdsa384.pfx\";alg=\"ecdsa-p384-sha384\"",
            ];
        await Assert.ThrowsAsync<ArgumentException>(() => CHttpSignatureEngine.SignRequestAsync(new ParsedHttpRequestParameters("GET", "https://localhost:5201/", HttpVersion.Version20, headers, body),
            new() { ClientCertificatePath = "signature-ecdsa384.pfx", ClientCertificateKeyPath = "testPassword" }, contentDigestHash));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task TestSignatureGeneration_NullInput(string? contentDigestHash)
    {
        string body = "Hello";
        List<string> headers = [
            "signature-input:s0=();keyid=\"ecdsa384.pfx\";alg=\"ecdsa-p384-sha384\"",
            ];
        var result = await CHttpSignatureEngine.SignRequestAsync(new ParsedHttpRequestParameters("GET", "https://localhost:5201/", HttpVersion.Version20, headers, body),
            new() { ClientCertificatePath = "signature-ecdsa384.pfx", ClientCertificateKeyPath = "testPassword" }, contentDigestHash);

        Assert.StartsWith("Status: Done", result);
        Assert.Contains("signature:s0=:", result);
        Assert.Contains($"content-digest:{Environment.NewLine}", result);
        Assert.Contains("SignatureBase", result);
    }

    [Theory]
    [InlineData("Content-Type")]
    [InlineData("content-type")]
    public async Task TestSignatureGeneration_ContentTypeHeader(string headerName)
    {
        List<string> headers = [
            $"{headerName}: application/json",
            "signature-input:s0=(\"content-type\" \"content-digest\" \"@method\");keyid=\"ecdsa384.pfx\";alg=\"ecdsa-p384-sha384\"",
            ];
        var result = await CHttpSignatureEngine.SignRequestAsync(new ParsedHttpRequestParameters("POST", "https://localhost:5201/", HttpVersion.Version20, headers, "{}"),
            new() { ClientCertificatePath = "signature-ecdsa384.pfx", ClientCertificateKeyPath = "testPassword" }, "sha256");

        Assert.StartsWith("Status: Done", result);
        Assert.Contains("signature:s0=:", result);
        Assert.Contains($"content-digest:sha-256=:{Convert.ToBase64String(SHA256.HashData("{}"u8))}:", result);
    }

    [Fact]
    public async Task ResponseWithContentTypeTest()
    {
        using var host = HttpServer.CreateHostBuilder(null, HttpProtocols.Http2, port: Port, configureServices:
            services =>
            {
                services.AddSignatureGenerator(options =>
                {
                    options.Algorithm = "ecdsa-p384-sha384";
                    options.ContentDigestHashAlgorithm = HashAlgorithmName.SHA256;
                    options.Components.Add("content-digest");
                    options.Components.Add("content-type");
                    options.KeyId = "ecdsa384.pfx";
                    options.SigningCertificate = X509CertificateLoader.LoadPkcs12FromFile("signature-ecdsa384.pfx", "testPassword", X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);
                });
            }, configureApp: app =>
            {
                app.UseSignatureGeneration();
                app.MapGet("/", async context =>
                {
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync("{}");
                });
            });
        await host.StartAsync(TestContext.Current.CancellationToken);

        var result = await CHttpSignatureEngine.ValidateResponseAsync(new ParsedHttpRequestBehavior(false, false, false, new(), System.Security.Authentication.SslProtocols.Tls13, 10000),
            new ParsedHttpRequestParameters("GET", "https://localhost:5201/", HttpVersion.Version20, [], string.Empty),
            new() { ClientCertificatePath = "signature-ecdsa384.pfx", ClientCertificateKeyPath = "testPassword" });

        Assert.Contains("Content-Type:application/json", result);
        Assert.Contains("Signature: VALID", result);
    }

    [Fact]
    public async Task MLDsa87_Test()
    {
        using var host = HttpServer.CreateHostBuilder(null, HttpProtocols.Http2, port: Port, configureServices:
            services =>
            {
                services.AddSignatureGenerator(options =>
                {
                    options.Algorithm = "ml-dsa-87";
                    options.ContentDigestHashAlgorithm = HashAlgorithmName.SHA256;
                    options.Components.Add("content-digest");
                    options.Components.Add("content-type");
                    options.KeyId = "mldsa87";
                    options.SigningCertificate = X509CertificateLoader.LoadPkcs12FromFile("signature-mldsa87.pfx", "testPassword", X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);
                });
            }, configureApp: app =>
            {
                app.UseSignatureGeneration();
                app.MapGet("/", async context =>
                {
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync("{}");
                });
            });
        await host.StartAsync(TestContext.Current.CancellationToken);

        var result = await CHttpSignatureEngine.ValidateResponseAsync(new ParsedHttpRequestBehavior(false, false, false, new(), System.Security.Authentication.SslProtocols.Tls13, 10000),
            new ParsedHttpRequestParameters("GET", "https://localhost:5201/", HttpVersion.Version20, [], string.Empty),
            new() { ClientCertificatePath = "signature-mldsa87.pfx", ClientCertificateKeyPath = "testPassword" });

        Assert.Contains("Content-Type:application/json", result);
        Assert.Contains("Signature: VALID", result);
    }


}
