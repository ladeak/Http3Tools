using System.Buffers;
using System.IO.Pipelines;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using CHttp.Abstractions;
using CHttp.Binders;
using CHttp.Data;
using CHttp.Http;
using CHttp.Writers;
using HttpMessageSigner.Core;

namespace CHttpExtension;

internal static class CHttpSignatureEngine
{
    internal static async Task<string> SignRequestAsync(ParsedHttpRequestParameters requestParameters, CertificatePaths certificatePaths)
    {
        var generator = new SampleSignatureGenerator();
        var request = new HttpRequestMessage(new HttpMethod(requestParameters.Method), new Uri(requestParameters.Uri, UriKind.Absolute));
        if (!string.IsNullOrWhiteSpace(requestParameters.Body))
            request.Content = new StringContent(requestParameters.Body);

        foreach (var header in (requestParameters.Headers ?? []).Select(x => new KeyValueDescriptor(x)))
            request.Headers.Add(header.GetKey(), header.GetValue());

        var certificate = CHttpEngine.LoadCertificate(certificatePaths);
        ArgumentNullException.ThrowIfNull(certificate);
        var signature = await generator.CreateSampleSignatureFromInputAsync(request, certificate);
        return signature;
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

internal sealed class SignatureValidatingWriter : IWriter
{
    private readonly IBufferedProcessor _contentProcessor;
    private readonly IConsole _console;
    private readonly HttpRequestDetails _requestDetails;
    private readonly SignatureValidator _signatureValidator;
    private readonly MemoryStream _stream;
    private HttpResponseInitials _initialResponse;

    public PipeWriter Buffer => _contentProcessor.Pipe;

    public SignatureValidatingWriter(IConsole console, HttpRequestDetails requestDetails, X509Certificate2 signatureCertificate)
    {
        _console = console ?? throw new ArgumentNullException(nameof(console));
        _requestDetails = requestDetails ?? throw new ArgumentNullException(nameof(requestDetails));
        _stream = new MemoryStream();
        _contentProcessor = new StreamBufferedProcessor(_stream);

        var signatureOptions = new SignatureValidationCoreOptions();
        signatureOptions.Certificates.Add("default", signatureCertificate);
        _signatureValidator = new SignatureValidator(signatureOptions, TimeProvider.System);
    }

    public async Task InitializeResponseAsync(HttpResponseInitials initials)
    {
        _contentProcessor.Cancel();
        await _contentProcessor.CompleteAsync(CancellationToken.None);

        PrintResponse(initials);
        _initialResponse = initials;
        _ = _contentProcessor.RunAsync(ProcessLine);
    }

    private void PrintResponse(HttpResponseInitials initials)
    {
        _console.WriteLine($"Status: {initials.ResponseStatus} Version: {initials.HttpVersion} Encoding: {initials.Encoding.WebName}");
        HeaderWriter.Write(initials.Headers, _console);
        HeaderWriter.Write(initials.ContentHeaders, _console);
        _console.WriteLine();
    }

    private Task ProcessLine(ReadOnlySequence<byte> line)
    {
        // Everything copied by the local memory stream.
        return Task.CompletedTask;
    }

    public async Task WriteSummaryAsync(HttpResponseHeaders? trailers, Summary summary)
    {
        await _contentProcessor.CompleteAsync(CancellationToken.None);

        // Print the content.
        var temporaryContentBuffer = ArrayPool<char>.Shared.Rent(checked((int)_stream.Length));
        _initialResponse.Encoding.TryGetChars(_stream.GetBuffer(), temporaryContentBuffer, out var writtenLength);
        _console.Write(temporaryContentBuffer.AsSpan(0, writtenLength));
        ArrayPool<char>.Shared.Return(temporaryContentBuffer);

        // Validate signature
        _stream.Seek(0, SeekOrigin.Begin);
        var proxyResponse = new HttpResponseMessage
        {
            StatusCode = _initialResponse.ResponseStatus,
            Content = new StreamContent(_stream)
        };

        foreach (var header in _initialResponse.Headers)
            proxyResponse.Headers.Add(header.Key, header.Value);
        foreach (var header in _initialResponse.ContentHeaders)
            proxyResponse.Headers.Add(header.Key, header.Value);
        if (trailers != null)
            foreach (var header in trailers)
                proxyResponse.TrailingHeaders.Add(header.Key, header.Value);
        proxyResponse.RequestMessage = HttpMessageSender.PrepareRequestAsync(_requestDetails);

        _console.WriteLine();
        if (trailers is { })
            HeaderWriter.Write(trailers, _console);
        summary.Length = _contentProcessor.Position;
        _console.WriteLine(summary.ToString());

        var isSignatureValid = (await _signatureValidator.ValidateSignatureAsync(proxyResponse)) ? "VALID" : "INVALID";
        _console.WriteLine($"Signature: {isSignatureValid}");
    }

    public Task CompleteAsync(CancellationToken token) => _contentProcessor.CompleteAsync(token);

    public async ValueTask DisposeAsync() => await CompleteAsync(CancellationToken.None);
}



