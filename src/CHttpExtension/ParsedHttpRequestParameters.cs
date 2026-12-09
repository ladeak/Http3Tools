using System.Net;
using System.Net.Quic;
using System.Runtime.Versioning;
using CHttp.Binders;

namespace CHttpExtension;

internal record class ParsedHttpRequestParameters(
    string Method, string Uri, Version Version, IEnumerable<string> Headers, string Body)
{
    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("linux")]
    public static ParsedHttpRequestParameters Parse(HttpRequestParameters requestParameters)
    {
        return new(requestParameters.Method, requestParameters.Uri, ParseHttpVersion(requestParameters.Version), requestParameters.Headers, requestParameters.Body);
    }

    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("linux")]
    private static Version ParseHttpVersion(string version)
    {
        var parsedVersion = VersionParser.Map(version);
#pragma warning disable CA2252 // This API requires opting into preview features
        if (parsedVersion == HttpVersion.Version30 && !QuicConnection.IsSupported)
            if (Environment.OSVersion.Platform == PlatformID.Unix)
                throw new InvalidOperationException($"QUIC is not supported or not available. Install libmsquic.so from your package registry: https://github.com/ladeak/Http3Tools/issues/68");
            else
                throw new InvalidOperationException($"QUIC is not supported or not available in folder {AppContext.BaseDirectory}.");
#pragma warning restore CA2252 // This API requires opting into preview features
        return parsedVersion;
    }
}


