using System.Security.Authentication;
using CHttp.Binders;

namespace CHttpExtension;

internal record class ParsedHttpRequestBehavior(bool EnableRedirects, bool EnableCertificateValidation,
    bool UseKerberosAuth, CertificatePaths CertPaths, SslProtocols TlsProtocols, double Timeout)
{
    public static ParsedHttpRequestBehavior Parse(HttpRequestBehavior requestBehavior)
    {
        SslProtocols parsedTlsProtocols = TlsVersionParser.Map(requestBehavior.TlsProtocols);
        return new(requestBehavior.EnableRedirects, requestBehavior.EnableCertificateValidation, requestBehavior.UseKerberosAuth,
           new CertificatePaths() { ClientCertificatePath = requestBehavior.ClientCertificatePath, ClientCertificateKeyPath = requestBehavior.ClientCertificateKeyPath }, parsedTlsProtocols, requestBehavior.Timeout);
    }
}


