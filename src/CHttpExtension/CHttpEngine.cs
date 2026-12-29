using System.Security.Cryptography.X509Certificates;
using CHttp.Abstractions;
using CHttp.Binders;
using CHttp.Data;
using CHttp.Http;
using CHttp.Performance;
using CHttp.Performance.Data;
using CHttp.Performance.Statitics;
using CHttp.Writers;

namespace CHttpExtension;

internal static class CHttpEngine
{
    private static readonly MemoryFileSystem FileSystem = new MemoryFileSystem();
    private static readonly string FileNotExistsMessage = "Results for '{0}' are not available";

    internal static async Task<string> SendRequestImplAsync(ParsedHttpRequestBehavior requestBehavior, ParsedHttpRequestParameters requestParameters)
    {
        X509Certificate2? clientCertificate = LoadCertificate(requestBehavior.CertPaths);
        var parsedTlsProtocols = TlsVersionParser.Map(requestBehavior.TlsProtocols);
        var httpBehavior = new HttpBehavior(requestBehavior.Timeout, false, string.Empty,
            new SocketBehavior(requestBehavior.EnableRedirects, requestBehavior.EnableCertificateValidation, requestBehavior.UseKerberosAuth, 1, AutomaticDecompression: true, clientCertificate, parsedTlsProtocols));
        var parsedHeaders = new List<KeyValueDescriptor>();
        foreach (string header in requestParameters.Headers ?? Enumerable.Empty<string>())
        {
            parsedHeaders.Add(new KeyValueDescriptor(header));
        }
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
        var writer = new WriterStrategy(outputBehavior, console: console);
        var client = new HttpMessageSender(writer, cookieContainer, new SingleSocketsHandlerProvider(), httpBehavior);
        await client.SendRequestAsync(requestDetails);
        await writer.CompleteAsync(CancellationToken.None);
        await cookieContainer.SaveAsync();

        return console.Text;
    }

    internal static async Task<string> PerfMeasureImplAsync(
        string? executionName,
        ParsedHttpRequestBehavior requestBehavior,
        ParsedHttpRequestParameters requestParameters,
        int requestCount,
        int clientsCount,
        bool sharedSocketsHandler,
        Action<string> callback,
        CancellationToken cancellationToken
    )
    {
        X509Certificate2? clientCertificate = LoadCertificate(requestBehavior.CertPaths);
        var httpBehavior = new HttpBehavior(requestBehavior.Timeout, false, string.Empty,
            new SocketBehavior(requestBehavior.EnableRedirects, requestBehavior.EnableCertificateValidation, requestBehavior.UseKerberosAuth, 1, AutomaticDecompression: false, clientCertificate, requestBehavior.TlsProtocols));
        var parsedHeaders = new List<KeyValueDescriptor>();
        foreach (string header in requestParameters.Headers ?? [])
        {
            parsedHeaders.Add(new KeyValueDescriptor(header));
        }
        var requestDetails = new HttpRequestDetails(
            new HttpMethod(requestParameters.Method),
            new Uri(requestParameters.Uri, UriKind.Absolute),
            requestParameters.Version,
            parsedHeaders);
        if (!string.IsNullOrWhiteSpace(requestParameters.Body))
            requestDetails = requestDetails with { Content = new StringContent(requestParameters.Body) };

        var performanceBehavior = new PerformanceBehavior(requestCount, clientsCount, sharedSocketsHandler);
        var console = new StringConsole();
        var cookieContainer = new MemoryCookieContainer();
        ISummaryPrinter printer;
        if (string.IsNullOrEmpty(executionName))
            printer = new StatisticsPrinter(console);
        else
            printer = new CompositePrinter(new StatisticsPrinter(console), new FilePrinter(executionName, FileSystem));
        var orchestrator = new PerformanceMeasureOrchestrator(printer, new StateConsole(callback), new Awaiter(), cookieContainer, new SingleSocketsHandlerProvider(), performanceBehavior);
        await orchestrator.RunAsync(requestDetails, httpBehavior, cancellationToken);
        return console.Text;
    }

    internal static async Task<string> GetDiffAsync(string file1, string file2)
    {
        if (!FilesExist(file1, file2, out var validationMessage))
            throw new ArgumentException(validationMessage);
        var console = new StringConsole(enableColoring: true);
        var session0 = await PerformanceFileHandler.LoadAsync(FileSystem, file1);
        var session1 = await PerformanceFileHandler.LoadAsync(FileSystem, file2);
        var comparer = new DiffPrinter(console);
        comparer.Compare(session0, session1);
        return console.Text;
    }

    internal static X509Certificate2? LoadCertificate(CertificatePaths certificatePaths)
    {
        if (string.IsNullOrWhiteSpace(certificatePaths.ClientCertificatePath))
            return null;

        if (!File.Exists(certificatePaths.ClientCertificatePath))
            throw new FileNotFoundException($"Certificate file '{certificatePaths.ClientCertificatePath}' does not exist.", certificatePaths.ClientCertificatePath);

        if (Path.GetExtension(certificatePaths.ClientCertificatePath) == ".pfx")
            return X509CertificateLoader.LoadPkcs12FromFile(certificatePaths.ClientCertificatePath, certificatePaths.ClientCertificateKeyPath, X509KeyStorageFlags.EphemeralKeySet);

        if (string.IsNullOrWhiteSpace(certificatePaths.ClientCertificateKeyPath))
            return X509CertificateLoader.LoadCertificateFromFile(certificatePaths.ClientCertificatePath);
        var clientCertificate = X509Certificate2.CreateFromPemFile(certificatePaths.ClientCertificatePath!, certificatePaths.ClientCertificateKeyPath);
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
#if NET10_0_OR_GREATER
            var exported = clientCertificate.ExportPkcs12(Pkcs12ExportPbeParameters.Default, null);
#else
            var exported = clientCertificate.Export(X509ContentType.Pkcs12);
#endif
            clientCertificate = X509CertificateLoader.LoadPkcs12(exported, null, X509KeyStorageFlags.EphemeralKeySet);
        }
        return clientCertificate;
    }

    private static bool FilesExist(string fileName1, string fileName2, out string error)
    {
        if (!FileSystem.Exists(fileName1))
        {
            error = string.Format(null, FileNotExistsMessage, fileName1);
            return false;
        }
        if (!FileSystem.Exists(fileName2))
        {
            error = string.Format(null, FileNotExistsMessage, fileName2);
            return false;
        }
        error = string.Empty;
        return true;
    }
}


