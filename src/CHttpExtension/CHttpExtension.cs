using System.Runtime.Versioning;
using Microsoft.JavaScript.NodeApi;

namespace CHttpExtension;

[JSExport]
public static class CHttpExt
{
    private static CancellationTokenSource _cancellationTokenSource = new();
    private static SemaphoreSlim _semaphore = new SemaphoreSlim(1);

    public static void SetMsQuicPath(string msquicPath)
    {
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", msquicPath);
        Environment.SetEnvironmentVariable("SSL_CERT_DIR", "/etc/ssl/certs");
    }

    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("linux")]
    public static async Task<string> SendRequestAsync(
        HttpRequestBehavior requestBehavior,
        HttpRequestParameters requestParameters)
    {
        var parsedRequestParameters = ParsedHttpRequestParameters.Parse(requestParameters);
        var parsedRequestBehavior = ParsedHttpRequestBehavior.Parse(requestBehavior);
        _cancellationTokenSource.Cancel();
        if (!await _semaphore.WaitAsync(TimeSpan.FromSeconds(5)))
            return "Cancelled";
        try
        {
            _cancellationTokenSource = new();
            return await CHttpEngine.SendRequestImplAsync(parsedRequestBehavior, parsedRequestParameters);
        }
        finally
        {
            _semaphore.Release();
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
        _cancellationTokenSource.Cancel();
        if (!await _semaphore.WaitAsync(TimeSpan.FromSeconds(5)))
            return "Cancelled";
        try
        {
            _cancellationTokenSource = new();
            return await CHttpEngine.PerfMeasureImplAsync(executionName, parsedRequestBehavior, parsedRequestParameters,
                requestCount, clientsCount, sharedSocketsHandler, callback, _cancellationTokenSource.Token);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public static Task<string> GetDiffAsync(string file1, string file2) => CHttpEngine.GetDiffAsync(file1, file2);

    public static void Cancel() => _cancellationTokenSource.Cancel();
}


