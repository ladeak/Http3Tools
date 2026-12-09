using System.Security.Authentication;
using CHttp.Binders;

namespace CHttpExtension;

internal record class ParsedHttpRequestBehavior(bool EnableRedirects, bool EnableCertificateValidation,
    bool UseKerberosAuth, string? ClientCertificatePath, string? ClientCertificateKeyPath, SslProtocols TlsProtocols, double Timeout)
{
    public static ParsedHttpRequestBehavior Parse(HttpRequestBehavior requestBehavior)
    {
        SslProtocols parsedTlsProtocols = TlsVersionParser.Map(requestBehavior.TlsProtocols);
        return new(requestBehavior.EnableRedirects, requestBehavior.EnableCertificateValidation, requestBehavior.UseKerberosAuth,
            requestBehavior.ClientCertificatePath, requestBehavior.ClientCertificateKeyPath, parsedTlsProtocols, requestBehavior.Timeout);
    }
}


