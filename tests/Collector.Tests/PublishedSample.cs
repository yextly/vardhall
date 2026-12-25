using System.Diagnostics;

namespace Yextly.Vardhall.Collector.Tests;

/// <summary>Publishes the sample once for all tests.</summary>
public sealed class PublishedSample : IDisposable
{
    private const string Runtime = "linux-x64";

    private readonly TemporaryFolder _folder = new();

    public PublishedSample()
    {
        var source = _folder.GetPath("source");
        CopyFolder(Path.Combine(AppContext.BaseDirectory, "sample"), source);

        Run(source, "build", "Copied", "--output", _folder.GetPath("copied"));

        Publish(source, "shared", "--self-contained", "false");
        Publish(source, "included", "--self-contained", "true");
        Publish(source, "single-shared", "--self-contained", "false", "-p:PublishSingleFile=true");
        Publish(source, "single", "--self-contained", "true", "-p:PublishSingleFile=true");
        Publish(source, "single-compressed", "--self-contained", "true", "-p:PublishSingleFile=true", "-p:EnableCompressionInSingleFile=true");
    }

    public string GetFolder(string form)
    {
        return _folder.GetPath(form);
    }

    public void Dispose()
    {
        _folder.Dispose();
    }

    private static void CopyFolder(string source, string destination)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static void Run(string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("dotnet", arguments)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
        };

        // Variables of the outer dotnet test would change how the inner build resolves its SDK
        foreach (var name in startInfo.Environment.Keys.Where(x => x.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            startInfo.Environment.Remove(name);
        }

        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"dotnet {string.Join(' ', arguments)} failed:\n{output}");
        }
    }

    private void Publish(string source, string form, params string[] arguments)
    {
        Run(source, ["publish", "Service", "--runtime", Runtime, "--output", GetFolder(form), $"-p:CopiedLibrary={_folder.GetPath("copied/Copied.dll")}", .. arguments]);
    }
}
