using System.Text;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Uploads;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class VmUploadTests
{
    [Fact]
    public void AnSbomOfSyftBecomesTheOneOfAVm()
    {
        var upload = Create(VmFile.Create());

        Assert.Equal((SbomUpload.Vm, "web-01", "", false, 2), (upload.Type, upload.Name, upload.Version, upload.IsLatest, upload.ComponentCount));
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero), upload.CreatedAt);
        // Only what it describes changes
        var expected = JsonNode.Parse(VmFile.Create())!;
        expected["metadata"]!["component"]!["type"] = "device";
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(upload.Content.Span)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADeviceIsAVmWithoutSayingIt(bool isVm)
    {
        var content = VmFile.Create("device");

        var upload = Create(content, isVm: isVm);

        Assert.Equal(SbomUpload.Vm, upload.Type);
        Assert.Equal(Encoding.UTF8.GetBytes(content), upload.Content);
    }

    /// <summary>Syft writes the same for a folder.</summary>
    [Fact]
    public void NobodySaidThatItIsAVm()
    {
        var upload = SbomUpload.Create(Encoding.UTF8.GetBytes(VmFile.Create()), "shop", "1", false, null);

        Assert.Equal(("file", "1"), (upload.Type, upload.Version));
        Assert.Null(upload.CreatedAt);
    }

    [Theory]
    [InlineData("container")]
    [InlineData("application")]
    [InlineData("platform")]
    [InlineData("operating-system")]
    public void OnlyAWholeMachineIsAVm(string type) => AssertRefused("Only the SBOM of a whole machine", VmFile.Create(type));

    [Fact]
    public void WhatAVmDoesNotHaveIsRefused()
    {
        AssertRefused("A VM has no version", VmFile.Create(), version: "24.04");
        AssertRefused("A VM has no version", VmFile.Create(), isLatest: true);
        AssertRefused("A VM has no version", VmFile.Create(), line: "24");
        AssertRefused("A VM has no version", VmFile.Create("device"), version: "24.04", isVm: false);
        AssertRefused("Only the SBOM of a container", VmFile.Create(), contains: ["applications/shop/1"]);
        AssertRefused("needs 1 to 251 characters", VmFile.Create(), name: " ");
        AssertRefused("needs 1 to 251 characters", VmFile.Create(), name: new string('a', 252));
        AssertRefused("cannot have control characters", VmFile.Create(), name: "web\u001b01");
    }

    [Theory]
    [InlineData("file")]
    [InlineData("device")]
    public void AnIncompleteMachineIsRefused(string type)
    {
        var bom = JsonNode.Parse(VmFile.Create(type))!;
        var components = bom["components"]!.AsArray();
        var system = components[0]!;

        components.RemoveAt(0);
        AssertRefused("names no operating system", bom.ToJsonString());

        components.Add(system);
        components[0]!["purl"] = "pkg:nuget/Quill@1.0";
        AssertRefused("no package of the operating system", bom.ToJsonString());

        ((JsonObject)components[0]!).Remove("purl");
        AssertRefused("no package of the operating system", bom.ToJsonString());
    }

    [Theory]
    [InlineData("pkg:rpm/rhel/openssl@3.0.7")]
    [InlineData("pkg:apk/alpine/openssl@3.0.7")]
    [InlineData("pkg:alpm/arch/openssl@3.0.7")]
    public void EveryPackageManagerCounts(string purl)
    {
        var bom = JsonNode.Parse(VmFile.Create())!;
        bom["components"]![1]!["purl"] = purl;

        Assert.Equal(SbomUpload.Vm, Create(bom.ToJsonString()).Type);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("yesterday")]
    public void WithoutItsTimeNobodyKnowsWhetherItIsOlder(string? time) => AssertRefused("does not say when it was made", VmFile.Create(time: time));

    [Theory]
    [InlineData("""{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": "device" } }, "components": [{ "type": 5 }] }""")]
    [InlineData("""{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": "device" } }, "components": [{ "type": "library", "a": 1, "a": 2 }] }""")]
    public void AWrongFileHasAReason(string content) => AssertRefused("not valid CycloneDX", content);

    [Fact]
    public void TheCommandNeedsAVersionOnlyForTheOthers()
    {
        var command = UploadCommand.Create();

        Assert.Empty(command.Parse(["--sbom", "a.json", "--name", "web-01", "--type", "vm", "--hub", "https://hub.example.com"]).Errors);
        Assert.NotEmpty(command.Parse(["--sbom", "a.json", "--name", "web-01", "--type", "server", "--hub", "https://hub.example.com"]).Errors);
        AssertRefused("Only a VM has no version. Add --version.", VmFile.Create("application"), "shop", isVm: false);
        AssertRefused("Only a VM has no version. Add --version.", VmFile.Create("file"), "shop", " ", isVm: false);
    }

    /// <summary>It would replace the entry of the VM with the same name.</summary>
    [Theory]
    [InlineData("application")]
    [InlineData("file")]
    [InlineData("container")]
    [InlineData("platform")]
    public void NothingElseHasTheVersionOfAVm(string type) => AssertRefused("is only for VMs", VmFile.Create(type), "web-01", " (vm) ", isVm: false);

    [Fact]
    public void TheComponentsCountAsOnThePages()
    {
        var bom = JsonNode.Parse(VmFile.Create(packages: ["openssl", "curl"]))!;
        bom["components"]!.AsArray().Add(bom["components"]![1]!.DeepClone());
        bom["components"]!.AsArray().Add(new JsonObject { ["type"] = "file", ["name"] = "/etc/hosts" });
        bom["components"]![2]!["components"] = new JsonArray(new JsonObject { ["type"] = "library", ["name"] = "inside" });

        Assert.Equal(4, Create(bom.ToJsonString()).DifferentComponents);
    }

    /// <summary>A new kind is forgotten easily, and then it looks like an application.</summary>
    [Fact]
    public void EveryKindOfBuildIsToldApart()
    {
        var project = new HubProject { Uuid = Guid.Empty, Name = "a", IsContainer = false, IsLatest = false, IsActive = true, Tags = [] };
        HubProject[] all = [project with { IsCluster = true }, project with { IsVm = true }, project with { IsBundle = true }, project with { IsContainer = true }, project];

        Assert.Equal(Enum.GetValues<ItemKind>().Where(x => x != ItemKind.Environment), all.Select(x => x.Kind));
        Assert.Equal(all.Length, all.Select(x => x.ProductKey).Distinct().Count());
        Assert.Same(project, Assert.Single(all, x => x.IsApplication));
    }

    private static SbomUpload Create(string content, string name = " Web-01 ", string? version = null, bool isLatest = false, string? line = null, IReadOnlyList<string>? contains = null, bool isVm = true) =>
        SbomUpload.Create(Encoding.UTF8.GetBytes(content), name, version, isLatest, line, contains, isVm);

    private static void AssertRefused(string expected, string content, string name = "web-01", string? version = null, bool isLatest = false, string? line = null, IReadOnlyList<string>? contains = null, bool isVm = true) =>
        Assert.Contains(expected, Assert.Throws<CollectionException>(() => Create(content, name, version, isLatest, line, contains, isVm)).Message, StringComparison.Ordinal);
}
