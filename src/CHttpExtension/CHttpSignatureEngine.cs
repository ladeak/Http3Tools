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
    internal static async Task<string> SignRequestAsync(ParsedHttpRequestParameters requestParameters, CertificatePaths certificatePaths, HashAlgorithmName? contentDigestHashAlgorithmName = null)
    {
        var generator = new SampleSignatureGenerator();
        var request = new HttpRequestMessage(new HttpMethod(requestParameters.Method), new Uri(requestParameters.Uri, UriKind.Absolute));
        if (!string.IsNullOrWhiteSpace(requestParameters.Body))
            request.Content = new StringContent(requestParameters.Body);

        foreach (var header in (requestParameters.Headers ?? []).Select(x => new KeyValueDescriptor(x)))
            request.Headers.Add(header.GetKey(), header.GetValue());

        var certificate = CHttpEngine.LoadCertificate(certificatePaths);
        ArgumentNullException.ThrowIfNull(certificate);
        var sampleSignatureResult = await generator.CreateSampleSignatureFromInputAsync(request, certificate, contentDigestHashAlgorithmName);
        StringBuilder sb = new();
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
}

