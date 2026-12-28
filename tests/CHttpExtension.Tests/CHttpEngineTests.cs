namespace CHttpExtension.Tests;

public class CHttpEngineTests
{
    [Theory]
    [InlineData("missing-certificate.pfx")]
    [InlineData("missing-certificate.pem")]
    public void LoadCertificate_FileDoesNotExist_ThrowsWithPath(string path)
    {
        var exception = Assert.Throws<FileNotFoundException>(() => CHttpEngine.LoadCertificate(new() { ClientCertificatePath = path }));

        Assert.Equal($"Certificate file '{path}' does not exist.", exception.Message);
        Assert.Equal(path, exception.FileName);
    }

    [Fact]
    public void LoadCertificate_NoPath_ReturnsNull()
    {
        Assert.Null(CHttpEngine.LoadCertificate(new()));
    }
}
