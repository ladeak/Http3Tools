using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CHttp.Binders;
using CHttp.Data;
using CHttp.Http;
using CHttp.Writers;
using HttpMessageSigner.Core;

namespace CHttpExtension;

internal static class CHttpSignatureEngine
{
    internal static async Task<string> SignRequestAsync(ParsedHttpRequestParameters requestParameters, CertificatePaths certificatePaths, string? contentDigestHashName)
    {
        var generator = new SampleSignatureGenerator();
        var requestDetails = new HttpRequestDetails(
            new HttpMethod(requestParameters.Method),
            new Uri(requestParameters.Uri, UriKind.Absolute),
            requestParameters.Version,
            (requestParameters.Headers ?? []).Select(x => new KeyValueDescriptor(x)).ToList());
        if (!string.IsNullOrWhiteSpace(requestParameters.Body))
            requestDetails = requestDetails with { Content = new StringContent(requestParameters.Body) };

        var request = HttpMessageSender.PrepareRequestAsync(requestDetails);

        var certificate = CHttpEngine.LoadCertificate(certificatePaths);
        ArgumentNullException.ThrowIfNull(certificate);

        var sampleSignatureResult = await generator.CreateSampleSignatureFromInputAsync(request, certificate, ParseContentDigestHash(contentDigestHashName));
        StringBuilder sb = new();
        sb.AppendLine($"Status: Done");
        sb.AppendLine($"signature:{sampleSignatureResult.Signature}");
        sb.AppendLine($"content-digest:{sampleSignatureResult.ContentDigest}");
        sb.AppendLine();
        sb.AppendLine("SignatureBase");
        sb.AppendLine(sampleSignatureResult.SignatureBase);

        return sb.ToString();
    }

    internal static async Task<string> ValidateResponseAsync(
        ParsedHttpRequestBehavior requestBehavior,
        ParsedHttpRequestParameters requestParameters,
        CertificatePaths signatureCertificatePath)
    {
        X509Certificate2? clientCertificate = CHttpEngine.LoadCertificate(requestBehavior.CertPaths);
        var parsedTlsProtocols = TlsVersionParser.Map(requestBehavior.TlsProtocols);
        var httpBehavior = new HttpBehavior(requestBehavior.Timeout, false, string.Empty,
            new SocketBehavior(requestBehavior.EnableRedirects, requestBehavior.EnableCertificateValidation, requestBehavior.UseKerberosAuth, 1, AutomaticDecompression: true, clientCertificate, parsedTlsProtocols));
        var parsedHeaders = new List<KeyValueDescriptor>();
        foreach (string header in requestParameters.Headers ?? Enumerable.Empty<string>())
            parsedHeaders.Add(new KeyValueDescriptor(header));

        var requestDetails = new HttpRequestDetails(
            new HttpMethod(requestParameters.Method),
            new Uri(requestParameters.Uri, UriKind.Absolute),
            requestParameters.Version,
            parsedHeaders);
        if (!string.IsNullOrWhiteSpace(requestParameters.Body))
            requestDetails = requestDetails with { Content = new StringContent(requestParameters.Body) };
        var outputBehavior = new OutputBehavior(LogLevel.Verbose, string.Empty);
        var console = new StringConsole();
        var cookieContainer = new MemoryCookieContainer();

        var signatureCertificate = CHttpEngine.LoadCertificate(signatureCertificatePath);
        if (signatureCertificate == null)
            return "Signature validating certificate cannot be loaded.";
        var writer = new SignatureValidatingWriter(console, requestDetails, signatureCertificate);
        var client = new HttpMessageSender(writer, cookieContainer, new SingleSocketsHandlerProvider(), httpBehavior);
        await client.SendRequestAsync(requestDetails);
        await writer.CompleteAsync(CancellationToken.None);
        await cookieContainer.SaveAsync();

        return console.Text;
    }

    private static HashAlgorithmName? ParseContentDigestHash(string? contentDigestHashName)
    {
        if (contentDigestHashName == null)
            return null;
        var input = contentDigestHashName.AsSpan().Trim();
        if (input.IsEmpty)
            return null;
        if (input.Equals("sha-256", StringComparison.OrdinalIgnoreCase) || input.Equals("sha256", StringComparison.OrdinalIgnoreCase))
            return HashAlgorithmName.SHA256;
        else if (input.Equals("sha-512", StringComparison.OrdinalIgnoreCase) || input.Equals("sha512", StringComparison.OrdinalIgnoreCase))
            return HashAlgorithmName.SHA512;
        throw new ArgumentException("Supported Content-Digest hash algorithms: sha-256, sha-512");
    }
}

