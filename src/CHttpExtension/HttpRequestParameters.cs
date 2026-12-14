using Microsoft.JavaScript.NodeApi;

namespace CHttpExtension;

[JSExport]
public class HttpRequestParameters
{
    public string Method { get; set; } = string.Empty;
    public string Uri { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public IEnumerable<string> Headers { get; set; } = [];
    public string Body { get; set; } = string.Empty;
}


