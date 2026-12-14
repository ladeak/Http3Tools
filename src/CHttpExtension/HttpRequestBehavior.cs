using Microsoft.JavaScript.NodeApi;

namespace CHttpExtension;

[JSExport]
public class HttpRequestBehavior
{
    public bool EnableRedirects { get; set; }
    public bool EnableCertificateValidation { get; set; }
    public bool UseKerberosAuth { get; set; }
    public string? ClientCertificatePath { get; set; }
    public string? ClientCertificateKeyPath { get; set; }
    public string? TlsProtocols { get; set; }
    public double Timeout { get; set; }
}


