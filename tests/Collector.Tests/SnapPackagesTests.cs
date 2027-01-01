using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Images;
using Yextly.Vardhall.Collector.Uploads;

namespace Yextly.Vardhall.Collector.Tests;

/// <summary>Without the release, Dependency-Track compares a package with every release of Ubuntu, and reports what was fixed long ago.</summary>
public sealed class SnapPackagesTests : IDisposable
{
    private const string OpenSsl = "pkg:deb/ubuntu/openssl@3.0.2-0ubuntu1.25";

    private static readonly DateOnly _today = new(2026, 1, 1);

    private readonly TemporaryFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Theory]
    [InlineData("/snap/core22/3177/usr/share/snappy/dpkg.yaml", "22.04")]
    [InlineData("snap/core24/2322/usr/share/snappy/dpkg.yaml", "24.04")]
    // The place on Fedora
    [InlineData("/var/lib/snapd/snap/core22/x1/usr/share/snappy/dpkg.yaml", "22.04")]
    public void TheNameOfABaseSaysItsRelease(string path, string release)
    {
        var bom = CreateBom((OpenSsl, path), ($"{OpenSsl}?arch=amd64", path));

        var snaps = ImageBomEnricher.AddSnapReleases(bom, root: null, _today);

        Assert.Equal([$"{OpenSsl}?distro=ubuntu-{release}", $"{OpenSsl}?arch=amd64&distro=ubuntu-{release}"], GetPurls(bom));
        Assert.Equal(2, snaps.Completed.Count);
        Assert.Empty(snaps.Unknown);
        Assert.Equal($"ubuntu-{release}", SourcePackageName.FindInstalled(GetPurls(bom)[0])!.Release);

        // A second time changes nothing
        Assert.Empty(ImageBomEnricher.AddSnapReleases(bom, root: null, _today).Completed);
    }

    [Theory]
    [InlineData("snapcraft-os-release-id: ubuntu\nsnapcraft-os-release-version-id: '22.04'\nname: snapd\nbase: null\n", "22.04")]
    [InlineData("snapcraft-os-release-version-id: \"24.04\"\nsnapcraft-os-release-id: 'ubuntu'\n", "24.04")]
    // The packages come from the system that built it, whatever its base is
    [InlineData("base: core22 # a comment\nsnapcraft-os-release-id: ubuntu\nsnapcraft-os-release-version-id: '24.04'\n", "24.04")]
    [InlineData("base: core22 # a comment\n", "22.04")]
    [InlineData("base: core22\nsnapcraft-os-release-id: debian\nsnapcraft-os-release-version-id: '12'\n", null)]
    [InlineData("base: core22\nsnapcraft-os-release-version-id: '24.04'\n", null)]
    [InlineData("base: [core22\n", null)]
    [InlineData("base: !<> core22\n", null)]
    [InlineData("base: \"\\UFFFFFFFF\"\n", null)]
    [InlineData("parts:\n  x:\n    base: core22\n", null)]
    [InlineData("snapcraft-os-release-id: ubuntu\nsnapcraft-os-release-version-id: '22.04&upstream=x'\n", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void AnotherSnapSaysItInItsFile(string? manifest, string? release)
    {
        if (manifest != null)
        {
            _folder.Write("snap/snapd/28332/snap/manifest.yaml", manifest);
        }

        var bom = CreateBom((OpenSsl, "/snap/snapd/28332/snap/manifest.yaml"));

        var snaps = ImageBomEnricher.AddSnapReleases(bom, new DirectoryInfo(_folder.GetPath("")), _today);

        Assert.Equal([release == null ? OpenSsl : $"{OpenSsl}?distro=ubuntu-{release}"], GetPurls(bom));
        Assert.Equal(release == null ? ["snapd"] : [], snaps.Unknown);
    }

    [Theory]
    [InlineData(OpenSsl, "/var/lib/dpkg/status")]
    [InlineData(OpenSsl, "/snap/../../secret/1/snap/manifest.yaml")]
    [InlineData($"{OpenSsl}#part", "/snap/core22/1/usr/share/snappy/dpkg.yaml")]
    [InlineData($"{OpenSsl}?distro=", "/snap/core22/1/usr/share/snappy/dpkg.yaml")]
    [InlineData(OpenSsl, "/home/me/snap/core22/1/usr/share/snappy/dpkg.yaml")]
    [InlineData($"{OpenSsl}?distro=ubuntu-26.04", "/snap/core22/1/usr/share/snappy/dpkg.yaml")]
    [InlineData("pkg:pypi/pip@24.0", "/snap/core22/1/usr/share/snappy/dpkg.yaml")]
    [InlineData("pkg:deb/debian/openssl@3.0.2", "/snap/core22/1/usr/share/snappy/dpkg.yaml")]
    public void NothingElseChanges(string purl, string path)
    {
        var bom = CreateBom((purl, path));

        var snaps = ImageBomEnricher.AddSnapReleases(bom, new DirectoryInfo(_folder.GetPath("")), _today);

        Assert.Equal([purl], GetPurls(bom));
        Assert.Empty(snaps.Completed);
        Assert.Empty(snaps.Unknown);
    }

    /// <summary>Ubuntu names later fixes as those of Pro, and Dependency-Track finds them only for a package without a release.</summary>
    [Theory]
    [InlineData("core", "2026-01-01", false)]
    [InlineData("core20", "2025-05-31", true)]
    [InlineData("core20", "2025-06-01", false)]
    [InlineData("core22", "2027-05-31", true)]
    [InlineData("other", "2025-06-30", true)]
    [InlineData("other", "2025-07-01", false)]
    public void AnOldReleaseIsLeftOut(string snap, string today, bool isAdded)
    {
        _folder.Write("snap/other/1/snap/manifest.yaml", "snapcraft-os-release-id: ubuntu\nsnapcraft-os-release-version-id: '24.10'\n");

        var snaps = ImageBomEnricher.AddSnapReleases(CreateBom((OpenSsl, $"/snap/{snap}/1/usr/x")), new DirectoryInfo(_folder.GetPath("")), DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal((isAdded ? 1 : 0, isAdded ? 0 : 1), (snaps.Completed.Count, snaps.Old.Count));
    }

    /// <summary>Syft lists them from several files, and a snap can be installed twice.</summary>
    [Theory]
    [InlineData("/snap/other/5/snap/snapcraft.yaml", "other")]
    [InlineData("/snap/other_test/5/snap/manifest.yaml", "other")]
    [InlineData("/snap/pc-kernel/5/usr/share/doc/linux-modules-6.8.0/changelog.Debian.gz", "pc-kernel")]
    public void EverySnapWithoutAReleaseIsNamed(string path, string snap)
    {
        Assert.Equal([snap], ImageBomEnricher.AddSnapReleases(CreateBom((OpenSsl, path)), root: null, _today).Unknown);
    }

    [Fact]
    public void AFileThatCannotBeReadLosesNothingElse()
    {
        _folder.Write("snap/snapd/1/snap/manifest.yaml", "base: core22");
        using var locked = new FileStream(_folder.GetPath("snap/snapd/1/snap/manifest.yaml"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var bom = CreateBom((OpenSsl, "/snap/snapd/1/snap/manifest.yaml"), (OpenSsl, "/snap/core26/1/usr/share/snappy/dpkg.yaml"));

        var enrichment = SbomEnrichment.Apply(bom, new DirectoryInfo(_folder.GetPath("")));

        Assert.Single(enrichment.Snaps.Completed);
        Assert.Contains(enrichment.Describe(), x => x.Contains("snapd. Their files do not say it", StringComparison.Ordinal));
    }

    [Fact]
    public void WhatIsNotKnownIsSaid()
    {
        var enrichment = SbomEnrichment.Apply(CreateBom((OpenSsl, "/snap/snapd/28332/snap/manifest.yaml"), (OpenSsl, "/snap/core26/3177/usr/share/snappy/dpkg.yaml")));

        Assert.True(enrichment.CanHaveChanged);
        var lines = enrichment.Describe().ToList();
        Assert.Contains("1 Ubuntu packages inside snaps got their release", lines);
        Assert.Contains(lines, x => x.Contains("snapd. Run \"vardhall enrich\" on the server, with --root /", StringComparison.Ordinal));
    }

    private static JsonObject CreateBom(params (string Purl, string Path)[] packages) => new()
    {
        ["bomFormat"] = "CycloneDX",
        ["components"] = new JsonArray([.. packages.Select(x => new JsonObject
        {
            ["type"] = "library",
            ["name"] = "openssl",
            ["purl"] = x.Purl,
            ["properties"] = new JsonArray(new JsonObject { ["name"] = "syft:package:foundBy", ["value"] = "snap-cataloger" }, new JsonObject { ["name"] = "syft:location:0:path", ["value"] = x.Path }),
        })]),
    };

    private static List<string> GetPurls(JsonObject bom) => [.. bom["components"]!.AsArray().Select(x => x!["purl"]!.GetValue<string>())];
}
