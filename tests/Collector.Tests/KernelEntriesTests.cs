using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Images;
using Yextly.Vardhall.Collector.Uploads;

namespace Yextly.Vardhall.Collector.Tests;

/// <summary>Syft lists the kernel of a server as packages, and again as files.</summary>
public sealed class KernelEntriesTests
{
    private const string Azure = "7.0.0-1024-azure";
    private const string AzureModules = $"pkg:deb/ubuntu/linux-modules-{Azure}@7.0.0-1024.25?arch=amd64&distro=ubuntu-26.04&upstream=linux-azure";

    private static readonly DateOnly _today = new(2027, 1, 1);

    [Theory]
    [InlineData(AzureModules, Azure)]
    [InlineData("pkg:deb/ubuntu/linux-modules-6.8.0-45-generic@6.8.0-45.45?arch=amd64&distro=ubuntu-24.04&upstream=linux", "6.8.0-45-generic")]
    [InlineData("pkg:deb/ubuntu/linux-modules-6.17.0-8-generic@6.17.0-8.8~24.04.1?arch=amd64&distro=ubuntu-24.04&upstream=linux-hwe-6.17", "6.17.0-8-generic")]
    [InlineData("pkg:deb/ubuntu/linux-modules-5.15.0-1100-aws@5.15.0-1100.107?arch=amd64&distro=ubuntu-22.04&upstream=linux-aws", "5.15.0-1100-aws")]
    [InlineData("pkg:deb/ubuntu/linux-modules-7.3.0-8-generic@7.3.0-8.8?arch=amd64&distro=ubuntu-26.10&upstream=linux", "7.3.0-8-generic")]
    public void ThePackageOfUbuntuIsEnough(string package, string kernel)
    {
        var bom = CreateBom(package, kernel);

        var kernels = ImageBomEnricher.RemoveRepeatedKernels(bom, _today);

        Assert.Equal(2, kernels.Count);
        Assert.Equal([kernel], kernels.Versions);
        Assert.Equal(["package", "zfs", "nvidia", "dkms", "other", "library"], GetNames(bom));
        // Nothing may point to what is gone
        Assert.Equal("""[{"ref":"library","dependsOn":["package"]},{"ref":"dkms","dependsOn":[]}]""", bom["dependencies"]!.ToJsonString());

        // A second time changes nothing
        Assert.Equal(0, ImageBomEnricher.RemoveRepeatedKernels(bom, _today).Count);
    }

    [Fact]
    public void TheCommandSaysIt()
    {
        var bom = CreateBom(AzureModules, Azure);

        var enrichment = SbomEnrichment.Apply(bom, day: _today);

        Assert.True(enrichment.CanHaveChanged);
        Assert.Contains($"2 entries of the kernel left out, because the packages of Ubuntu describe it too: {Azure}", enrichment.Describe());
    }

    /// <summary>Then Ubuntu names all fixes as those of Ubuntu Pro, and Dependency-Track does not find them.</summary>
    [Theory]
    [InlineData("2027-05-31", 2)]
    [InlineData("2027-06-01", 0)]
    public void AfterTheSupportOfAReleaseBothDescriptionsStay(string today, int count) =>
        Assert.Equal(count, ImageBomEnricher.RemoveRepeatedKernels(CreateBom("pkg:deb/ubuntu/linux-modules-5.15.0-170-generic@5.15.0-170.180?arch=amd64&distro=ubuntu-22.04&upstream=linux", "5.15.0-170-generic"), DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture)).Count);

    [Theory]
    // Another kernel than the installed package
    [InlineData(AzureModules, "7.0.0-1023-azure")]
    [InlineData(AzureModules, "7.0.0-1024-generic")]
    // Only Ubuntu Pro has its problems
    [InlineData("pkg:deb/ubuntu/linux-modules-5.4.0-216-generic@5.4.0-216.236?arch=amd64&distro=ubuntu-20.04&upstream=linux", "5.4.0-216-generic")]
    [InlineData("pkg:deb/ubuntu/linux-modules-5.15.0-73-fips@5.15.0-73.80%2Bfips1?arch=amd64&distro=ubuntu-22.04&upstream=linux-fips", "5.15.0-73-fips")]
    [InlineData("pkg:deb/ubuntu/linux-modules-6.8.0-1001-azure-fips@6.8.0-1001.1?arch=amd64&distro=ubuntu-24.04&upstream=linux-azure-fips", "6.8.0-1001-azure-fips")]
    [InlineData("pkg:deb/ubuntu/linux-modules-6.14.0-1001-realtime@6.14.0-1001.1?arch=amd64&distro=ubuntu-24.04&upstream=linux-realtime-6.14", "6.14.0-1001-realtime")]
    // After an upgrade from 24.04, or newer than this list
    [InlineData("pkg:deb/ubuntu/linux-modules-6.17.0-8-generic@6.17.0-8.8~24.04.1?arch=amd64&distro=ubuntu-26.04&upstream=linux-hwe-6.17", "6.17.0-8-generic")]
    [InlineData("pkg:deb/ubuntu/linux-modules-6.8.0-45-generic@6.8.0-45.45?arch=amd64&distro=ubuntu-26.04&upstream=linux", "6.8.0-45-generic")]
    [InlineData("pkg:deb/ubuntu/linux-modules-6.8.0-1015-azure@6.8.0-1015.17?arch=amd64&distro=ubuntu-26.04&upstream=linux-azure", "6.8.0-1015-azure")]
    [InlineData("pkg:deb/ubuntu/linux-modules-7.9.0-1001-azure@7.9.0-1001.1?arch=amd64&distro=ubuntu-26.04&upstream=linux-azure-7.9", "7.9.0-1001-azure")]
    // Ubuntu publishes only a small part of its problems
    [InlineData("pkg:deb/ubuntu/linux-modules-6.14.0-1001-nvidia@6.14.0-1001.1?arch=amd64&distro=ubuntu-24.04&upstream=linux-nvidia-6.14", "6.14.0-1001-nvidia")]
    // No release, one that nobody knows, or no source
    [InlineData("pkg:deb/ubuntu/linux-modules-6.8.0-45-generic@6.8.0-45.45?arch=amd64&upstream=linux", "6.8.0-45-generic")]
    [InlineData("pkg:deb/ubuntu/linux-modules-6.8.0-45-generic@6.8.0-45.45?arch=amd64&distro=ubuntu-24.99&upstream=linux", "6.8.0-45-generic")]
    [InlineData("pkg:deb/ubuntu/linux-modules-6.11.0-1-custom@6.11.0-1?arch=amd64&distro=ubuntu-26.04", "6.11.0-1-custom")]
    // Another maker, or somebody who built it
    [InlineData("pkg:deb/ubuntu/linux-modules-6.11.0-108019-invented@6.11.0?arch=amd64&distro=ubuntu-26.04&upstream=linux-invented", "6.11.0-108019-invented")]
    [InlineData("pkg:deb/ubuntu/linux-image-7.1.2-custom@7.1.2-1?arch=amd64&distro=ubuntu-26.04&upstream=linux-upstream", "7.1.2-custom")]
    [InlineData("pkg:deb/ubuntu/linux-modules-7.1.2-1-custom@7.1.2-1?arch=amd64&distro=ubuntu-26.04&upstream=linux-upstream", "7.1.2-1-custom")]
    // The original version, which Ubuntu builds for tests
    [InlineData("pkg:deb/ubuntu/linux-modules-6.8.1-060801-generic@6.8.1-060801.202403151937?arch=amd64&distro=ubuntu-26.04&upstream=linux", "6.8.1-060801-generic")]
    // Ubuntu publishes no problems for these sources
    [InlineData("pkg:deb/ubuntu/linux-image-7.0.0-1024-azure@7.0.0-1024.25?arch=amd64&distro=ubuntu-26.04&upstream=linux-signed-azure", Azure)]
    [InlineData("pkg:deb/debian/linux-image-6.12.57+deb13-amd64@6.12.57-1?arch=amd64&upstream=linux-signed-amd64%406.12.57%2B1", "6.12.57+deb13-amd64")]
    [InlineData("pkg:deb/debian/linux-modules-7.0.0-1024-azure@7.0.0?upstream=linux", Azure)]
    [InlineData("pkg:rpm/fedora/kernel-core@6.17.1-300.fc43?arch=x86_64", "6.17.1-300.fc43.x86_64")]
    public void AKernelThatNothingElseNamesStays(string package, string kernel)
    {
        var bom = CreateBom(package, kernel);
        var before = bom.ToJsonString();

        Assert.Equal(0, ImageBomEnricher.RemoveRepeatedKernels(bom, _today).Count);
        Assert.Equal(before, bom.ToJsonString());
    }

    [Fact]
    public void AnSbomWithoutAKernelStays()
    {
        var bom = new JsonObject { ["bomFormat"] = "CycloneDX", ["components"] = new JsonArray(new JsonObject { ["type"] = "library", ["name"] = "linux-kernel", ["version"] = Azure }, new JsonObject { ["type"] = "library", ["name"] = "modules", ["purl"] = AzureModules }) };

        // Only what Syft calls a kernel is one
        Assert.Equal(0, ImageBomEnricher.RemoveRepeatedKernels(bom, _today).Count);
        Assert.Equal(2, bom["components"]!.AsArray().Count);
    }

    private static JsonObject CreateBom(string package, string kernel) => new()
    {
        ["bomFormat"] = "CycloneDX",
        ["components"] = new JsonArray(
            new JsonObject { ["type"] = "library", ["bom-ref"] = "package", ["name"] = "package", ["purl"] = package },
            Create("kernel", kernel, "linux-kernel", ("syft:location:0:path", $"boot/vmlinuz-{kernel}")),
            Create("module", "UNKNOWN", "linux-kernel-module", ("syft:location:0:path", $"usr/lib/modules/{kernel}/kernel/drivers/net/a.ko.zst"), ("syft:metadata:kernelVersion", kernel)),
            // From the packages linux-main-modules-zfs and linux-modules-nvidia
            Create("zfs", "2.4", "linux-kernel-module", ("syft:location:0:path", $"/lib/modules/{kernel}/ubuntu/dkms/zfs/zfs.ko"), ("syft:metadata:kernelVersion", kernel)),
            Create("nvidia", "580.1", "linux-kernel-module", ("syft:location:0:path", $"usr/lib/modules/{kernel}/kernel/nvidia-580/nvidia.ko"), ("syft:metadata:kernelVersion", kernel)),
            Create("dkms", "2.0", "linux-kernel-module", ("syft:location:0:path", $"usr/lib/modules/{kernel}/updates/dkms/c.ko"), ("syft:metadata:kernelVersion", kernel)),
            Create("other", "1.0", "linux-kernel-module", ("syft:location:0:path", "usr/lib/modules/5.0.0-1-generic/kernel/d.ko"), ("syft:metadata:kernelVersion", "5.0.0-1-generic")),
            new JsonObject { ["type"] = "library", ["bom-ref"] = "library", ["name"] = "library" }),
        ["dependencies"] = new JsonArray(
            new JsonObject { ["ref"] = "library", ["dependsOn"] = new JsonArray("package", "module") },
            new JsonObject { ["ref"] = "module", ["dependsOn"] = new JsonArray("kernel") },
            new JsonObject { ["ref"] = "dkms", ["dependsOn"] = new JsonArray("kernel") }),
    };

    private static JsonObject Create(string name, string version, string type, params (string Name, string Value)[] properties) => new()
    {
        ["type"] = "library",
        ["bom-ref"] = name,
        ["name"] = name,
        ["version"] = version,
        ["purl"] = $"pkg:generic/{name}@{Uri.EscapeDataString(version)}",
        ["properties"] = new JsonArray([.. properties.Prepend(("syft:package:type", type)).Select(x => (JsonNode)new JsonObject { ["name"] = x.Item1, ["value"] = x.Item2 })]),
    };

    private static List<string> GetNames(JsonObject bom) => [.. bom["components"]!.AsArray().Select(x => x!["name"]!.GetValue<string>())];
}
