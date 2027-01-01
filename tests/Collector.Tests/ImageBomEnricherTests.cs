using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Images;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class ImageBomEnricherTests
{
    private const string UbuntuRuntime = "pkg:nuget/Microsoft.NETCore.App.Runtime.ubuntu.26.04-x64@10.0.12";
    private const string PublishedRuntime = "pkg:nuget/Microsoft.NETCore.App.Runtime.linux-x64@10.0.12";

    [Theory]
    [InlineData(UbuntuRuntime, PublishedRuntime)]
    [InlineData("pkg:nuget/Microsoft.AspNetCore.App.Runtime.rhel.10-arm64@9.0.1", "pkg:nuget/Microsoft.AspNetCore.App.Runtime.linux-arm64@9.0.1")]
    [InlineData("pkg:nuget/Microsoft.NETCore.App.Runtime.alpine.3.23-x64@10.0.12", "pkg:nuget/Microsoft.NETCore.App.Runtime.linux-musl-x64@10.0.12")]
    [InlineData(PublishedRuntime, null)]
    [InlineData("pkg:nuget/Microsoft.NETCore.App.Runtime.linux-musl-x64@10.0.12", null)]
    [InlineData("pkg:nuget/Microsoft.NETCore.App.Runtime.freebsd.14-x64@10.0.12", null)]
    [InlineData("pkg:nuget/Contoso.Runtime.ubuntu.26.04-x64@1.0.0", null)]
    public void OnlyARuntimeBuiltByADistributionHasAnotherPublishedName(string purl, string? expected)
    {
        Assert.Equal(expected, RuntimePackageName.FindPublishedPurl(purl));
    }

    [Fact]
    public void ThePublishedNameIsAddedNextToTheOriginalOne()
    {
        var bom = CreateBom(UbuntuRuntime);

        ImageBomEnricher.AddRuntimeNames(bom);

        var components = bom["components"]!.AsArray();
        Assert.Equal([UbuntuRuntime, PublishedRuntime], components.Select(x => x!["purl"]!.GetValue<string>()));
        Assert.Equal("Microsoft.NETCore.App.Runtime.linux-x64", components[1]!["name"]!.GetValue<string>());
        Assert.Equal("10.0.12", components[1]!["version"]!.GetValue<string>());
        Assert.Equal(UbuntuRuntime, components[1]!["properties"]![0]!["value"]!.GetValue<string>());
    }

    [Fact]
    public void ARuntimeInsideAnotherComponentIsFound()
    {
        var bom = CreateBom("pkg:generic/parent@1");
        bom["components"]![0]!["components"] = CreateBom(UbuntuRuntime)["components"]!.DeepClone();

        Assert.Equal([PublishedRuntime], ImageBomEnricher.AddRuntimeNames(bom));
    }

    [Fact]
    public void APublishedNameThatIsAlreadyListedIsNotAddedAgain()
    {
        var bom = CreateBom(UbuntuRuntime, UbuntuRuntime);

        Assert.Single(ImageBomEnricher.AddRuntimeNames(bom));
        Assert.Empty(ImageBomEnricher.AddRuntimeNames(bom));
    }

    /// <summary>.NET reads half of a character without a word, and cannot write it.</summary>
    [Fact]
    public async Task ADamagedTextIsReportedAndLeavesNoFile()
    {
        using var folder = new TemporaryFolder();
        folder.Write("damaged.json", """{ "bomFormat": "CycloneDX", "components": [{ "name": "\ud800" }] }""");
        folder.Write("out.json", "of an earlier run");

        var (exitCode, error) = await EnrichAsync(folder.GetPath("damaged.json"), folder.GetPath("out.json"));

        Assert.Equal(1, exitCode);
        Assert.StartsWith("No SBOM was written. The SBOM is not valid CycloneDX", error, StringComparison.Ordinal);
        Assert.False(File.Exists(folder.GetPath("out.json")));
    }

    [Theory]
    [InlineData("""{ "bomFormat": "CycloneDX", "components": [{ "name": "\ud800" }] }""")]
    [InlineData("{ \"bomFormat\": ")]
    [InlineData("""{ "bomFormat": "CycloneDX", "components": [{ "name": "café" }] }""")]
    public async Task ADamagedFileThatIsAlsoTheResultIsKept(string content)
    {
        using var folder = new TemporaryFolder();
        // The last one is damaged only because it is not in UTF-8
        await File.WriteAllBytesAsync(folder.GetPath("sbom.json"), Encoding.Latin1.GetBytes(content), TestContext.Current.CancellationToken);

        var (exitCode, error) = await EnrichAsync(folder.GetPath("sbom.json"), folder.GetPath("sbom.json"));

        Assert.Equal(1, exitCode);
        Assert.StartsWith("No SBOM was written.", error, StringComparison.Ordinal);
        Assert.Equal(content, await File.ReadAllTextAsync(folder.GetPath("sbom.json"), Encoding.Latin1, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TheResultCanReplaceTheFile()
    {
        using var folder = new TemporaryFolder();
        folder.Write("sbom.json", CreateBom(UbuntuRuntime).ToJsonString());

        var (exitCode, _) = await EnrichAsync(folder.GetPath("sbom.json"), folder.GetPath("sbom.json"));

        Assert.Equal(0, exitCode);
        Assert.Contains(PublishedRuntime, await File.ReadAllTextAsync(folder.GetPath("sbom.json"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public void TheResultIsValidCycloneDx()
    {
        var bom = CreateBom(UbuntuRuntime);

        ImageBomEnricher.AddRuntimeNames(bom);

        var result = CycloneDX.Json.Validator.Validate(bom.ToJsonString(), CycloneDX.SpecificationVersion.v1_6);
        Assert.True(result.Valid, string.Join('\n', result.Messages ?? []));
    }

    [Theory]
    [InlineData("pkg:nuget/Contoso%20Tools%20for%20.NET@1.0", true)]
    [InlineData("pkg:nuget/%D0%9F%D1%80%D0%B8%D0%BC%D0%B5%D1%80%20one@1.0", true)]
    [InlineData("pkg:nuget/%D0%9F%D1%80%D0%B8%D0%BC%D0%B5%D1%80@1.0", false)]
    [InlineData("pkg:nuget/Contoso.Unterst%C3%BCtzung@1.0", false)]
    [InlineData("pkg:nuget/Contoso.Unterstützung@1.0", false)]
    [InlineData("pkg:nuget/Contoso%40Tools@1.0", true)]
    [InlineData("pkg:nuget/Contoso..Tools@1.0", true)]
    [InlineData("PKG:NuGet/Contoso%20Tools", true)]
    [InlineData("pkg:nuget/Contoso.Tools_2-x64@1.0%2Bbuild%20one", false)]
    [InlineData("pkg:nuget/Contoso.Tools?checksum=sha1:%20a", false)]
    [InlineData(UbuntuRuntime, false)]
    [InlineData("pkg:generic/Contoso%20Tools@1.0", false)]
    [InlineData("pkg:npm/%40contoso/tools@1.0", false)]
    public void OnlyANameThatNuGetRefusesIsUnusable(string purl, bool expected)
    {
        Assert.Equal(expected, NuGetPackageName.IsUnusable(purl));
    }

    /// <summary>Each of these letters has two bytes, and Dependency-Track stores each byte with nine characters.</summary>
    [Theory]
    [InlineData(56, "1", false)]
    [InlineData(57, "1", true)]
    [InlineData(55, "1%2F2%2F3", false)]
    [InlineData(56, "%2F", true)]
    [InlineData(56, "/", true)]
    [InlineData(56, "@", true)]
    public void ANameWithOtherLettersIsUnusableOnlyWhenItsUrlIsTooLong(int letters, string version, bool expected)
    {
        // 18 for each letter and 16 for the rest, so 56 of them need exactly the 1024 that fit
        var purl = $"pkg:nuget/{string.Concat(Enumerable.Repeat("%D0%9F", letters))}.abc@{version}";

        Assert.Equal(expected, NuGetPackageName.IsUnusable(purl));
    }

    [Fact]
    public void AComponentWithAnUnusableNameStaysWithoutItsPackageUrl()
    {
        const string Real = "pkg:nuget/Contoso.Tools@1.0";
        const string Translated = "pkg:nuget/%D0%9F%D1%80%D0%B8%D0%BC%D0%B5%D1%80%20one@1.0";
        var bom = CreateBom(Real, Translated);
        bom["components"]![0]!["components"] = CreateBom(Translated)["components"]!.DeepClone();
        bom["components"]![0]!["components"]![0]!["bom-ref"] = "inside";

        Assert.Equal(["component", "component"], ImageBomEnricher.RemoveUnusableNames(bom));

        var components = ImageBomEnricher.Flatten(bom["components"]!.AsArray()).ToList();
        Assert.Equal(["component-0", "inside", "component-1"], components.Select(x => x["bom-ref"]!.GetValue<string>()));
        Assert.Equal([Real, null, null], components.Select(x => x["purl"]?.GetValue<string>()));
        Assert.True(CycloneDX.Json.Validator.Validate(bom.ToJsonString(), CycloneDX.SpecificationVersion.v1_6).Valid);
        Assert.Empty(ImageBomEnricher.RemoveUnusableNames(bom));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("""{"spdxVersion":"SPDX-2.3"}""")]
    [InlineData("""{"bomFormat":"CycloneDX","metadata":{},"metadata":{}}""")]
    public void AnotherFormatFails(string content)
    {
        Assert.Throws<CollectionException>(() => ImageBomEnricher.Read(Encoding.UTF8.GetBytes(content)));
    }

    [Fact]
    public void AnSbomWithoutComponentsFails()
    {
        Assert.Throws<CollectionException>(() => ImageBomEnricher.AddRuntimeNames(new JsonObject { ["bomFormat"] = "CycloneDX" }));
    }

    /// <summary>The limit stands for a full disk: the start of the result is written, and then nothing more. Only the message is another one.</summary>
    [Theory]
    [InlineData("sbom.json")]
    [InlineData("out.json")]
    public async Task AResultThatDoesNotFitOnTheDiskChangesNothing(string output)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs the limits of Linux");
        using var folder = new TemporaryFolder();
        var content = CreateBom([.. Enumerable.Range(0, 200).Select(x => $"pkg:generic/part-{x}@1.0")]).ToJsonString();
        folder.Write("sbom.json", content);
        // In blocks of 512 bytes. The SBOM fits, and the result is larger, because it has lines
        var limit = (content.Length / 512) + 2;

        // The runtime writes its code to a file in the memory, for which the limit counts too
        var start = new ProcessStartInfo("sh", ["-c", "trap '' XFSZ; ulimit -f \"$0\"; exec dotnet \"$@\"", $"{limit}", Path.Combine(AppContext.BaseDirectory, "vardhall.dll"), "enrich", "--sbom", folder.GetPath("sbom.json"), "--out", folder.GetPath(output)]) { RedirectStandardError = true };
        start.Environment["DOTNET_EnableWriteXorExecute"] = "0";
        start.Environment["DOTNET_EnableDiagnostics"] = "0";
        var (exitCode, error) = await RunAsync(start);

        Assert.Equal(1, exitCode);
        Assert.Contains("too large for the file system", error, StringComparison.Ordinal);
        Assert.Equal(content, await File.ReadAllTextAsync(folder.GetPath("sbom.json"), TestContext.Current.CancellationToken));
        Assert.Equal([folder.GetPath("sbom.json")], Directory.GetFiles(folder.Directory.FullName));
    }

    [Fact]
    public async Task AReplacedFileKeepsItsRights()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Needs the rights of Linux");
            return;
        }

        using var folder = new TemporaryFolder();
        folder.Write("sbom.json", CreateBom(UbuntuRuntime).ToJsonString());
        File.SetUnixFileMode(folder.GetPath("sbom.json"), UnixFileMode.UserRead | UnixFileMode.UserWrite);

        var (exitCode, _) = await EnrichAsync(folder.GetPath("sbom.json"), folder.GetPath("sbom.json"));

        Assert.Equal(0, exitCode);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(folder.GetPath("sbom.json")));
    }

    /// <summary>A link is replaced, and what it points to is not changed.</summary>
    [Theory]
    [InlineData("sbom.json")]
    [InlineData("missing.json")]
    public async Task ALinkIsReplacedByTheResult(string target)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Links need administrator rights on Windows");
        using var folder = new TemporaryFolder();
        var content = CreateBom(UbuntuRuntime).ToJsonString();
        folder.Write("sbom.json", content);
        File.CreateSymbolicLink(folder.GetPath("out.json"), target);

        var (exitCode, error) = await EnrichAsync(folder.GetPath("sbom.json"), folder.GetPath("out.json"));

        Assert.Equal((0, ""), (exitCode, error));
        Assert.Equal(content, await File.ReadAllTextAsync(folder.GetPath("sbom.json"), TestContext.Current.CancellationToken));
        Assert.Null(new FileInfo(folder.GetPath("out.json")).LinkTarget);
        Assert.Contains(PublishedRuntime, await File.ReadAllTextAsync(folder.GetPath("out.json"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.False(File.Exists(folder.GetPath("missing.json")));
    }

    [Fact]
    public async Task ADamagedFileThatIsReadThroughALinkIsKept()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Links need administrator rights on Windows");
        using var folder = new TemporaryFolder();
        folder.Write("out.json", "damaged");
        File.CreateSymbolicLink(folder.GetPath("sbom.json"), "out.json");

        var (exitCode, _) = await EnrichAsync(folder.GetPath("sbom.json"), folder.GetPath("out.json"));

        Assert.Equal(1, exitCode);
        Assert.Equal("damaged", await File.ReadAllTextAsync(folder.GetPath("out.json"), TestContext.Current.CancellationToken));
    }

    /// <summary>Such as one that another user wrote. To delete it, only the folder matters.</summary>
    [Fact]
    public async Task AnEarlierResultThatCannotBeReadIsReplaced()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "Needs the rights of Linux, and root can read everything");
        using var folder = new TemporaryFolder();
        var content = CreateBom(UbuntuRuntime).ToJsonString();
        folder.Write("sbom.json", content);
        // As long as the SBOM, because otherwise it is not read
        folder.Write("out.json", new string('x', content.Length));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(folder.GetPath("out.json"), UnixFileMode.None);
        }

        var (exitCode, error) = await EnrichAsync(folder.GetPath("sbom.json"), folder.GetPath("out.json"));

        Assert.Equal((0, ""), (exitCode, error));
        Assert.Contains(PublishedRuntime, await File.ReadAllTextAsync(folder.GetPath("out.json"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    /// <summary>The command itself, because it writes the file.</summary>
    private static Task<(int ExitCode, string Error)> EnrichAsync(string sbom, string output) =>
        RunAsync(new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "vardhall.dll"), "enrich", "--sbom", sbom, "--out", output]) { RedirectStandardError = true });

    private static async Task<(int ExitCode, string Error)> RunAsync(ProcessStartInfo start)
    {
        using var process = Process.Start(start)!;
        var error = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        return (process.ExitCode, error);
    }

    private static JsonObject CreateBom(params string[] purls)
    {
        return new JsonObject
        {
            ["bomFormat"] = "CycloneDX",
            ["specVersion"] = "1.6",
            ["version"] = 1,
            ["components"] = new JsonArray([.. purls.Select((x, i) => (JsonNode)new JsonObject
            {
                ["type"] = "library",
                ["bom-ref"] = $"component-{i}",
                ["name"] = "component",
                ["purl"] = x,
            })]),
        };
    }
}
