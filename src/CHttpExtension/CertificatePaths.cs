using Microsoft.JavaScript.NodeApi;

namespace CHttpExtension;

[JSExport]
public sealed class CertificatePaths
{
    public string? ClientCertificatePath { get; set; }
    public string? ClientCertificateKeyPath { get; set; }
}


