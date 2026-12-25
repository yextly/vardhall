using System.Text;

namespace Yextly.Vardhall.Collector.Tests;

internal sealed class TemporaryFolder : IDisposable
{
    public DirectoryInfo Directory { get; } = System.IO.Directory.CreateTempSubdirectory("vardhall-");

    public string GetPath(string relativePath)
    {
        return Path.Combine(Directory.FullName, relativePath);
    }

    public void Write(string relativePath, string content = "content")
    {
        Write(relativePath, Encoding.UTF8.GetBytes(content));
    }

    public void Write(string relativePath, byte[] content)
    {
        var fileName = GetPath(relativePath);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fileName)!);
        File.WriteAllBytes(fileName, content);
    }

    public void Dispose()
    {
        Directory.Delete(recursive: true);
    }
}
