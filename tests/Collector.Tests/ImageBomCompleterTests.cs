using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Images;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class ImageBomCompleterTests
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

        ImageBomCompleter.AddRuntimeNames(bom);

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

        Assert.Equal([PublishedRuntime], ImageBomCompleter.AddRuntimeNames(bom));
    }

    [Fact]
    public void APublishedNameThatIsAlreadyListedIsNotAddedAgain()
    {
        var bom = CreateBom(UbuntuRuntime, UbuntuRuntime);

        Assert.Single(ImageBomCompleter.AddRuntimeNames(bom));
        Assert.Empty(ImageBomCompleter.AddRuntimeNames(bom));
    }

    /// <summary>.NET reads half of a character without a word, and cannot write it.</summary>
    [Fact]
    public async Task ADamagedTextIsReportedAndLeavesNoFile()
    {
        using var folder = new TemporaryFolder();
        folder.Write("damaged.json", """{ "bomFormat": "CycloneDX", "components": [{ "name": "\ud800" }] }""");
        folder.Write("out.json", "of an earlier run");

        // The command itself, because it writes the file
        using var process = Process.Start(new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "vardhall.dll"), "complete", "--sbom", folder.GetPath("damaged.json"), "--out", folder.GetPath("out.json")]) { RedirectStandardError = true })!;
        var error = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, process.ExitCode);
        Assert.StartsWith("No SBOM was written. The SBOM is not valid CycloneDX", error, StringComparison.Ordinal);
        Assert.False(File.Exists(folder.GetPath("out.json")));
    }

    [Fact]
    public void TheResultIsValidCycloneDx()
    {
        var bom = CreateBom(UbuntuRuntime);

        ImageBomCompleter.AddRuntimeNames(bom);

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

        Assert.Equal(["component", "component"], ImageBomCompleter.RemoveUnusableNames(bom));

        var components = ImageBomCompleter.Flatten(bom["components"]!.AsArray()).ToList();
        Assert.Equal(["component-0", "inside", "component-1"], components.Select(x => x["bom-ref"]!.GetValue<string>()));
        Assert.Equal([Real, null, null], components.Select(x => x["purl"]?.GetValue<string>()));
        Assert.True(CycloneDX.Json.Validator.Validate(bom.ToJsonString(), CycloneDX.SpecificationVersion.v1_6).Valid);
        Assert.Empty(ImageBomCompleter.RemoveUnusableNames(bom));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("""{"spdxVersion":"SPDX-2.3"}""")]
    [InlineData("""{"bomFormat":"CycloneDX","metadata":{},"metadata":{}}""")]
    public void AnotherFormatFails(string content)
    {
        Assert.Throws<CollectionException>(() => ImageBomCompleter.Read(Encoding.UTF8.GetBytes(content)));
    }

    [Fact]
    public void AnSbomWithoutComponentsFails()
    {
        Assert.Throws<CollectionException>(() => ImageBomCompleter.AddRuntimeNames(new JsonObject { ["bomFormat"] = "CycloneDX" }));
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
