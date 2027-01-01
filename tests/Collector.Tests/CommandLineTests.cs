using System.Diagnostics;
using System.Text;

namespace Yextly.Vardhall.Collector.Tests;

/// <summary>Runs the command itself, because a part of what it prints is written only there.</summary>
public sealed class CommandLineTests : IDisposable
{
    private readonly TemporaryFolder _folder = new();

    public void Dispose()
    {
        _folder.Dispose();
    }

    /// <summary>A terminal would obey them.</summary>
    [Fact]
    public async Task EnrichShowsNoControlCharactersOfTheSbom()
    {
        _folder.Write("cluster.json", """{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": "platform", "purl": "pkg:k8s/k8s.io%2Fkubernetes@1.35.6" } }, "components": [{ "type": "library", "name": "x", "purl": "pkg:k8s/x\u001b[31mred\nAdded: y@1.0" }] }""");

        var (exitCode, text) = await RunAsync("enrich", "--sbom", _folder.GetPath("cluster.json"), "--out", _folder.GetPath("out.json"));

        Assert.Equal(0, exitCode);
        Assert.Contains("nothing is found for it: pkg:k8s/x?[31mred Added: y@1.0", text, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', text);
        // Only the message changes, not the SBOM
        Assert.Contains("x\\u001B[31mred", await File.ReadAllTextAsync(_folder.GetPath("out.json"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnrichSaysWhenNothingWasMissing()
    {
        _folder.Write("app.json", """{ "bomFormat": "CycloneDX", "components": [{ "type": "library", "name": "x" }] }""");

        var (exitCode, text) = await RunAsync("enrich", "--sbom", _folder.GetPath("app.json"), "--out", _folder.GetPath("out.json"));

        Assert.Equal((0, "No name was missing"), (exitCode, text.Trim()));
        Assert.True(File.Exists(_folder.GetPath("out.json")));
    }

    /// <summary>It fails before anything is sent to the address.</summary>
    [Fact]
    public async Task WithoutEnrichingAClusterNeedsItsNamesBefore()
    {
        _folder.Write("cluster.json", """{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": "platform", "purl": "pkg:k8s/k8s.io%2Fkubernetes@1.35.6" } }, "components": [{ "type": "library", "name": "x" }] }""");

        var (exitCode, text) = await RunAsync("upload", "--sbom", _folder.GetPath("cluster.json"), "--name", "cluster-1", "--version", "1.35.6", "--no-enrich", "--hub", "http://127.0.0.1:9");

        Assert.Equal(1, exitCode);
        Assert.Contains("Run \"vardhall enrich\" on it first.", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CollectShowsNoControlCharactersOfAFileName()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("A file name cannot have control characters on Windows");
        }

        SampleManifests.WriteApplication(_folder, "app/");
        _folder.Write("app/lib\u001b[31mred.so");

        var (exitCode, text) = await RunAsync("collect", "--dotnet", _folder.GetPath("app"), "--out", _folder.GetPath("out.json"));

        Assert.Equal(0, exitCode);
        Assert.Contains("Unidentified: lib?[31mred.so", text, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', text);
    }

    /// <summary>Each of them fails before anything is sent to the address.</summary>
    [Theory]
    [InlineData("The first library of \"App\" has the type \"x?[31mred\"", "collect", "--dotnet", "{folder}/app", "--out", "{folder}/out.json")]
    [InlineData("The container x?[31mred has no version", "link", "environments/contoso/test", "--from", "{folder}/environment.json", "--hub", "http://127.0.0.1:9")]
    [InlineData("The section \"x?[31mred\" is not known", "configure", "--settings", "{folder}/settings.json", "--dependency-track", "http://127.0.0.1:9")]
    [InlineData("missing?[31mred", "apis", "--manifests", "{folder}/missing\u001b[31mred", "--name", "shop", "--version", "1", "--out", "{folder}/out.json")]
    [InlineData("missing?[31mred", "upload", "--sbom", "{folder}/missing\u001b[31mred", "--name", "shop", "--version", "1", "--hub", "http://127.0.0.1:9")]
    [InlineData("x?[31mred", "x\u001b[31mred")]
    public async Task NoFailureShowsControlCharacters(string expected, params string[] arguments)
    {
        SampleManifests.WriteApplication(_folder, "app/");
        _folder.Write("app/App.deps.json", SampleManifests.Dependencies.Replace("\"App/1.2.3\": { \"type\": \"project\"", "\"App/1.2.3\": { \"type\": \"x\\u001b[31mred\"", StringComparison.Ordinal));
        _folder.Write("environment.json", """{ "bomFormat": "CycloneDX", "metadata": { "component": { "name": "contoso/test" }, "timestamp": "2026-12-31T00:00:00Z", "properties": [{ "name": "vardhall:environment:kind", "value": "environment" }] }, "components": [{ "type": "container", "name": "x\u001b[31mred" }] }""");
        _folder.Write("settings.json", """{ "registries": [], "x\u001b[31mred": {} }""");

        var (exitCode, text) = await RunAsync([.. arguments.Select(x => x.Replace("{folder}", _folder.Directory.FullName, StringComparison.Ordinal))]);

        Assert.Equal(1, exitCode);
        Assert.Contains(expected, text, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', text);
    }

    [Fact]
    public async Task TheHelpKeepsItsLines()
    {
        var (exitCode, text) = await RunAsync("--help");

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain('?', text.Replace("-?", "", StringComparison.Ordinal));
        Assert.True(text.Split('\n').Length > 10, text);
    }

    private static async Task<(int ExitCode, string Text)> RunAsync(params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "vardhall.dll"), .. arguments])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.Environment["VARDHALL_HUB_KEY"] = "invented-key";
        start.Environment["VARDHALL_DEPENDENCY_TRACK_KEY"] = "invented-key";

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        return (process.ExitCode, await output.ConfigureAwait(false) + await error.ConfigureAwait(false));
    }
}
