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
    [InlineData("pkg:nuget/%D0%9F%D1%80%D0%B8%D0%BC%D0%B5%D1%80@1.0", true)]
    [InlineData("pkg:nuget/Contoso.Unterst%C3%BCtzung@1.0", true)]
    [InlineData("pkg:nuget/Contoso%40Tools@1.0", true)]
    [InlineData("pkg:nuget/Contoso..Tools@1.0", true)]
    [InlineData("PKG:NuGet/Contoso%20Tools", true)]
    [InlineData("pkg:nuget/Contoso.Tools_2-x64@1.0%2Bbuild%20one", false)]
    [InlineData("pkg:nuget/Contoso.Tools?checksum=sha1:%20a", false)]
    [InlineData(UbuntuRuntime, false)]
    [InlineData("pkg:generic/Contoso%20Tools@1.0", false)]
    [InlineData("pkg:npm/%40contoso/tools@1.0", false)]
    public void OnlyANameThatNuGetRefusesIsImpossible(string purl, bool expected)
    {
        Assert.Equal(expected, NuGetPackageName.IsImpossible(purl));
    }

    [Fact]
    public void AComponentWithAnImpossibleNameStaysWithoutItsPackageUrl()
    {
        const string Real = "pkg:nuget/Contoso.Tools@1.0";
        const string Translated = "pkg:nuget/%D0%9F%D1%80%D0%B8%D0%BC%D0%B5%D1%80@1.0";
        var bom = CreateBom(Real, Translated);
        bom["components"]![0]!["components"] = CreateBom(Translated)["components"]!.DeepClone();
        bom["components"]![0]!["components"]![0]!["bom-ref"] = "inside";

        Assert.Equal(["component", "component"], ImageBomCompleter.RemoveImpossibleNames(bom));

        var components = ImageBomCompleter.Flatten(bom["components"]!.AsArray()).ToList();
        Assert.Equal(["component-0", "inside", "component-1"], components.Select(x => x["bom-ref"]!.GetValue<string>()));
        Assert.Equal([Real, null, null], components.Select(x => x["purl"]?.GetValue<string>()));
        Assert.True(CycloneDX.Json.Validator.Validate(bom.ToJsonString(), CycloneDX.SpecificationVersion.v1_6).Valid);
        Assert.Empty(ImageBomCompleter.RemoveImpossibleNames(bom));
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
