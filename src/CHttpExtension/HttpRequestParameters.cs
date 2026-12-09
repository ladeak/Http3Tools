namespace CHttpExtension;

public class HttpRequestParameters
{
    public required string Method { get; set; }
    public required string Uri { get; set; }
    public required string Version { get; set; }
    public required IEnumerable<string> Headers { get; set; }
    public required string Body { get; set; }
}


