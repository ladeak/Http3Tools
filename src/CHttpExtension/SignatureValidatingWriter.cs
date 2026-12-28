using System.Buffers;
using System.IO.Pipelines;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using CHttp.Abstractions;
using CHttp.Data;
using CHttp.Http;
using CHttp.Writers;
using HttpMessageSigner.Core;

namespace CHttpExtension;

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
        int streamLength = checked((int)_stream.Length);
        var temporaryContentBuffer = ArrayPool<char>.Shared.Rent(streamLength);
        _initialResponse.Encoding.TryGetChars(_stream.GetBuffer().AsSpan(0, streamLength), temporaryContentBuffer, out var writtenLength);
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
            proxyResponse.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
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



