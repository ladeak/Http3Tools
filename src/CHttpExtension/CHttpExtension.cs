using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.JavaScript.NodeApi;

namespace CHttpExtension;

[JSExport]
public static class CHttpExt
{
    private static CancellationTokenSource CancellationTokenSource = new();
    private static SemaphoreSlim Semaphore = new(1);

    public static void SetMsQuicPath(string msquicPath)
    {
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", msquicPath);
        Environment.SetEnvironmentVariable("SSL_CERT_DIR", "/etc/ssl/certs");
        PreloadOpenSsl();
    }

    [DllImport("libc")] private static extern nint dlopen(string file, int flags);
    private static void PreloadOpenSsl()
    {
        const int RtldNow = 0x2, RtldDeepbind = 0x8;
        if (OperatingSystem.IsLinux())
            dlopen("libssl.so.3", RtldNow | RtldDeepbind); // Using the system OpenSSL library to avoid conflicts with the one bundled with NodeJS.
    }

    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("linux")]
    public static async Task<string> SendRequestAsync(
        HttpRequestBehavior requestBehavior,
        HttpRequestParameters requestParameters)
    {
        var parsedRequestParameters = ParsedHttpRequestParameters.Parse(requestParameters);
        var parsedRequestBehavior = ParsedHttpRequestBehavior.Parse(requestBehavior);
        CancellationTokenSource.Cancel();
        if (!await Semaphore.WaitAsync(TimeSpan.FromSeconds(5)))
            return "Cancelled";
        try
        {
            CancellationTokenSource = new();
            return await CHttpEngine.SendRequestImplAsync(parsedRequestBehavior, parsedRequestParameters);
        }
        finally
        {
            Semaphore.Release();
        }
    }

    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("linux")]
    public static async Task<string> PerfMeasureAsync(
       string executionName,
       HttpRequestBehavior requestBehavior,
       HttpRequestParameters requestParameters,
       int requestCount,
       int clientsCount,
       bool sharedSocketsHandler,
       Action<string> callback
   )
    {
        var parsedRequestParameters = ParsedHttpRequestParameters.Parse(requestParameters);
        var parsedRequestBehavior = ParsedHttpRequestBehavior.Parse(requestBehavior);
        CancellationTokenSource.Cancel();
        if (!await Semaphore.WaitAsync(TimeSpan.FromSeconds(5)))
            return "Cancelled";
        try
        {
            CancellationTokenSource = new();
            return await CHttpEngine.PerfMeasureImplAsync(executionName, parsedRequestBehavior, parsedRequestParameters,
                requestCount, clientsCount, sharedSocketsHandler, callback, CancellationTokenSource.Token);
        }
        finally
        {
            Semaphore.Release();
        }
    }

    public static Task<string> GetDiffAsync(string file1, string file2) => CHttpEngine.GetDiffAsync(file1, file2);


    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("linux")]
    public static async Task<string> SignRequestAsync(
        HttpRequestParameters requestParameters,
        CertificatePaths signingCertificate,
        string? contentDigestHashName)
    {
        var parsedRequestParameters = ParsedHttpRequestParameters.Parse(requestParameters);
        CancellationTokenSource.Cancel();
        if (!await Semaphore.WaitAsync(TimeSpan.FromSeconds(5)))
            return "Cancelled";
        try
        {
            CancellationTokenSource = new();
            return await CHttpSignatureEngine.SignRequestAsync(parsedRequestParameters, signingCertificate, contentDigestHashName);
        }
        finally
        {
            Semaphore.Release();
        }
    }

    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("linux")]
    public static async Task<string> ValidateResponseAsync(
        HttpRequestBehavior requestBehavior,
        HttpRequestParameters requestParameters,
        CertificatePaths signingCertificate)
    {
        var parsedRequestParameters = ParsedHttpRequestParameters.Parse(requestParameters);
        var parsedRequestBehavior = ParsedHttpRequestBehavior.Parse(requestBehavior);
        CancellationTokenSource.Cancel();
        if (!await Semaphore.WaitAsync(TimeSpan.FromSeconds(5)))
            return "Cancelled";
        try
        {
            CancellationTokenSource = new();
            return await CHttpSignatureEngine.ValidateResponseAsync(parsedRequestBehavior, parsedRequestParameters, signingCertificate);
        }
        finally
        {
            Semaphore.Release();
        }
    }

    public static void Cancel() => CancellationTokenSource.Cancel();
}


