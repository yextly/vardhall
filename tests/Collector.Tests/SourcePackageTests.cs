using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Images;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class SourcePackageTests
{
    private const string Runtime = "pkg:deb/ubuntu/dotnet-runtime-10.0@10.0.12-0ubuntu1~24.04.1?arch=amd64&distro=ubuntu-24.04&upstream=dotnet10%4010.0.112-10.0.12-0ubuntu1~24.04.1";
    private const string LibC = "pkg:deb/ubuntu/libc6@2.39-0ubuntu8.6?arch=amd64&distro=ubuntu-24.04&upstream=glibc";
    private const string LibCBin = "pkg:deb/ubuntu/libc-bin@2.39-0ubuntu8.6?arch=amd64&distro=ubuntu-24.04&upstream=glibc";
    private const string GlibC = "pkg:deb/ubuntu/glibc@2.39-0ubuntu8.6?arch=source&distro=ubuntu-24.04";

    [Theory]
    [InlineData(LibC, GlibC)]
    // The source has a version of its own
    [InlineData(Runtime, "pkg:deb/ubuntu/dotnet10@10.0.112-10.0.12-0ubuntu1~24.04.1?arch=source&distro=ubuntu-24.04")]
    // An epoch, and characters that are escaped
    [InlineData("pkg:deb/debian/libstdc%2B%2B6@1%3A14.2.0-19%2Bb1?arch=amd64&distro=debian-13&upstream=gcc-14%401%3A14.2.0-19", "pkg:deb/debian/gcc-14@1%3A14.2.0-19?arch=source&distro=debian-13")]
    [InlineData("pkg:deb/ubuntu/libfoo@1%3A1.0%2Bds-1?upstream=foo%2B%2B", "pkg:deb/ubuntu/foo%2B%2B@1%3A1.0%2Bds-1?arch=source")]
    [InlineData("pkg:apk/alpine/libssl3@3.0.7-r0?arch=x86_64&distro=alpine-3.17.0&upstream=openssl", "pkg:apk/alpine/openssl@3.0.7-r0?arch=source&distro=alpine-3.17.0")]
    [InlineData("pkg:apk/alpine/zlib@1.2.13-r0?arch=x86_64&distro=alpine-3.17.0", null)]
    [InlineData("pkg:deb/alpine/libssl3@3.0.7-r0?upstream=openssl", null)]
    [InlineData("pkg:apk/ubuntu/libssl3@3.0.7-r0?upstream=openssl", null)]
    [InlineData("pkg:deb/ubuntu/bash@5.2.21-2ubuntu4?arch=amd64&distro=ubuntu-24.04", null)]
    [InlineData("pkg:deb/ubuntu/bash@5.2.21-2ubuntu4?upstream=", null)]
    [InlineData("pkg:deb/ubuntu/bash@5.2.21-2ubuntu4?upstream=%401.0", null)]
    [InlineData("pkg:deb/ubuntu/bash@5.2.21-2ubuntu4?upstream=bash%40", null)]
    [InlineData("pkg:deb/ubuntu/bash", null)]
    [InlineData("pkg:rpm/redhat/glibc-common@2.39-1.el10?upstream=glibc-2.39-1.el10.src.rpm", null)]
    [InlineData("pkg:nuget/glibc@1.0.0?upstream=other", null)]
    public void TheSourceIsNamedAsItIsPublished(string purl, string? expected)
    {
        Assert.Equal(expected, SourcePackageName.FindSource(purl)?.Purl);
    }

    [Fact]
    public void EachSourceIsAddedOnceWithAllItsPackages()
    {
        var bom = CreateBom(LibC, LibCBin, Runtime);

        Assert.Equal(["glibc", "dotnet10"], ImageBomCompleter.AddSourcePackages(bom).Select(x => x.Name));

        var components = bom["components"]!.AsArray();
        Assert.Equal(5, components.Count);
        Assert.Equal(GlibC, components[3]!["purl"]!.GetValue<string>());
        Assert.Equal([LibC, LibCBin], components[3]!["properties"]!.AsArray().Select(x => x!["value"]!.GetValue<string>()));
    }

    [Fact]
    public void AlpinePackagesOfOneSourceAddItOnce()
    {
        var bom = CreateBom(
            "pkg:apk/alpine/libcrypto3@3.0.7-r0?arch=x86_64&distro=alpine-3.17.0&upstream=openssl",
            "pkg:apk/alpine/libssl3@3.0.7-r0?arch=x86_64&distro=alpine-3.17.0&upstream=openssl",
            "pkg:apk/alpine/busybox@1.35.0-r29?arch=x86_64&distro=alpine-3.17.0",
            "pkg:apk/alpine/ssl_client@1.35.0-r29?arch=x86_64&distro=alpine-3.17.0&upstream=busybox");

        Assert.Equal(["openssl"], ImageBomCompleter.AddSourcePackages(bom).Select(x => x.Name));
        Assert.Empty(ImageBomCompleter.AddSourcePackages(bom));
    }

    [Fact]
    public void AnInstalledPackageWithTheNameOfTheSourceIsEnough()
    {
        var bom = CreateBom("pkg:deb/ubuntu/openssl@3.0.13-0ubuntu3.6?arch=amd64&distro=ubuntu-24.04", "pkg:deb/ubuntu/libssl3t64@3.0.13-0ubuntu3.6?arch=amd64&distro=ubuntu-24.04&upstream=openssl");

        Assert.Empty(ImageBomCompleter.AddSourcePackages(bom));
    }

    [Fact]
    public void ASecondRunAddsNothing()
    {
        var bom = CreateBom(LibC, Runtime);
        ImageBomCompleter.AddSourcePackages(bom);
        var before = bom.ToJsonString();

        Assert.Empty(ImageBomCompleter.AddSourcePackages(bom));
        Assert.Equal(before, bom.ToJsonString());
    }

    [Fact]
    public void TheResultIsValidCycloneDx()
    {
        var bom = CreateBom(LibC, LibCBin, Runtime);

        ImageBomCompleter.AddSourcePackages(bom);

        var result = CycloneDX.Json.Validator.Validate(bom.ToJsonString(), CycloneDX.SpecificationVersion.v1_6);
        Assert.True(result.Valid, string.Join('\n', result.Messages ?? []));
    }

    [Theory]
    [InlineData("""{"bomFormat":"CycloneDX"}""")]
    [InlineData("""{"bomFormat":"CycloneDX","components":[{"purl":7}]}""")]
    public void ABrokenFileFails(string content)
    {
        Assert.Throws<CollectionException>(() => ImageBomCompleter.AddSourcePackages(JsonNode.Parse(content)!.AsObject()));
    }

    private static JsonObject CreateBom(params string[] purls) => new()
    {
        ["bomFormat"] = "CycloneDX",
        ["specVersion"] = "1.6",
        ["version"] = 1,
        ["components"] = new JsonArray([.. purls.Select((x, i) => (JsonNode)new JsonObject { ["type"] = "library", ["bom-ref"] = $"component-{i}", ["name"] = "component", ["purl"] = x })]),
    };
}
