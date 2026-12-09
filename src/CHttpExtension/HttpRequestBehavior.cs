namespace CHttpExtension;

public class HttpRequestBehavior
{
    public required bool EnableRedirects { get; set; }
    public required bool EnableCertificateValidation { get; set; }
    public required bool UseKerberosAuth { get; set; }
    public required string? ClientCertificatePath { get; set; }
    public required string? ClientCertificateKeyPath { get; set; }
    public required string? TlsProtocols { get; set; }
    public required double Timeout { get; set; }
}


