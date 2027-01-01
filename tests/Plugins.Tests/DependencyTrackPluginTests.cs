using System.Net;
using System.Text.Json.Nodes;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Tests;
using Yextly.Vardhall.Collector.Uploads;
using Yextly.Vardhall.DependencyTrackPlugin;
using Yextly.Vardhall.Hub.Tests;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Plugins.Tests;

public sealed class DependencyTrackPluginTests : PluginContractTests, IDisposable
{
    private const string Id = "dependency-track";
    private const string SourceKey = "odt_secret-key-of-the-tests";
    private const string Address = "http://dependency-track.internal.example.com";
    private const string Purl = "pkg:nuget/Example.Json@1.0.0";

    private readonly FakeHub _source = new();
    private readonly HttpClient _client;
    private readonly LogLines _log = new();
    private readonly JsonObject _shop;
    private readonly JsonObject _library;

    static DependencyTrackPluginTests() => Environment.SetEnvironmentVariable(DependencyTrackConnection.KeyVariable, SourceKey);

    public DependencyTrackPluginTests()
    {
        _client = new HttpClient(_source, disposeHandler: false);
        _shop = _source.AddBuild("CONTAINER", "registry.example.com/shop", "1.4.0", latest: true, tags: ["env:west/test", "ENV: east/test", "line:1.4", "other"]);
        _library = _source.AddComponent(_shop, "Example.Json", "1.0.0", $"{Purl}?arch=x64");
        _source.AddFinding(_shop, _library, "CVE-2026-1", "CRITICAL", 9.8, alias: new JsonObject { ["cveId"] = "CVE-2026-1", ["ghsaId"] = "GHSA-aaaa-bbbb-cccc" }, isExploited: true, likelihood: 0.25);
        _source.AddFinding(_shop, _source.AddComponent(_shop, "other", null, null), "CVE-2026-1", "CRITICAL", 9.8);
        _source.Vulnerabilities["NVD/CVE-2026-1"] = ([new JsonObject { ["cveId"] = "CVE-2026-1", ["ghsaId"] = "GHSA-aaaa-bbbb-cccc" }], [_shop]);
    }

    public void Dispose()
    {
        _client.Dispose();
        _source.Dispose();
        _log.Dispose();
    }

    private protected override Task<TestedPlugin> StartAsync() => TestedPlugin.StartAsync(
        PluginWebHost.Create([.. TestedPlugin.Options, "--dependency-track", Address], services =>
        {
            var client = new DependencyTrackClient(_client, new Uri(Address), SourceKey);
            services.AddSingleton(client);
            services.AddSingleton<IHub>(new DependencyTrackHub(client));
            services.AddLogging(x => x.ClearProviders().AddProvider(_log));
        }),
        () => _source.Override = _ => FakeHub.Refuse(HttpStatusCode.InternalServerError, $"{SourceKey} was sent to {Address}"),
        () =>
        {
            _source.Gate = new TaskCompletionSource().Task;
            return GivenUp();
        },
        SourceKey,
        "internal.example.com");

    [Fact]
    public async Task TheKeyCanComeFromAFile()
    {
        using var folder = new TemporaryFolder();
        folder.Write("key", $"{SourceKey}\n");
        Environment.SetEnvironmentVariable(DependencyTrackConnection.KeyVariable, null);

        await using var plugin = PluginWebHost.Create([.. TestedPlugin.Options, "--dependency-track", Address, "--key-file", folder.GetPath("key")]);

        Assert.Equal("The answer has (key)", DependencyTrackConnection.Redact($"The answer has {SourceKey}"));
    }

    [Fact]
    public async Task ABuildHasWhatDependencyTrackKnowsAboutIt()
    {
        var bundle = _source.Server.AddBundle("suite", "7.0", ("registry.example.com/shop", "1.4.0", [("Shop", "2.0")]), ("registry.example.com/empty", "1", []));
        var failed = _source.Server.Add("failed-upload", "1");
        failed.Remove("classifier");
        await using var plugin = await StartAsync();

        var builds = (await TestedPlugin.ReadAsync(plugin.Inventory.GetBuilds(new BuildsRequest { PluginId = Id }, TestedPlugin.Headers()))).Select(x => x.Build).OfType<Build>().ToList();

        var shop = builds.Single(x => x.Id == FakeHub.GetId(_shop).ToString());
        Assert.Equal((BuildKind.Container, "registry.example.com/shop", "1.4.0", true, true, "1.4"), (shop.Kind, shop.Name, shop.Version, shop.IsNewest, shop.IsActive, Assert.Single(shop.VersionLines)));
        Assert.Equal(["east/test", "west/test"], shop.Environments);
        Assert.NotNull(shop.CheckedAt);

        var suite = builds.Single(x => x.Id == FakeHub.GetId(bundle).ToString());
        Assert.Equal(BuildKind.Bundle, suite.Kind);
        Assert.Equal(["Shop 2.0"], suite.Containers.Single(x => x.Name == "registry.example.com/shop").Applications.Select(x => $"{x.Name} {x.Version}"));
        Assert.Empty(suite.Containers.Single(x => x.Name == "registry.example.com/empty").Applications);

        var empty = builds.Single(x => x.Name == "failed-upload");
        Assert.Null(empty.SbomImportedAt);
        Assert.Equal(BuildKind.Unspecified, empty.Kind);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, StatusCode.FailedPrecondition, "BOM_UPLOAD and PROJECT_CREATION_UPLOAD")]
    [InlineData(HttpStatusCode.Forbidden, StatusCode.FailedPrecondition, "BOM_UPLOAD and PROJECT_CREATION_UPLOAD")]
    [InlineData(HttpStatusCode.NotFound, StatusCode.FailedPrecondition, "error 404")]
    [InlineData(HttpStatusCode.Conflict, StatusCode.Unavailable, "error 409")]
    [InlineData(HttpStatusCode.ServiceUnavailable, StatusCode.Unavailable, "error 503")]
    public async Task AnUploadThatDependencyTrackDoesNotTakeIsAFailure(HttpStatusCode answer, StatusCode expected, string reason)
    {
        _source.Override = _ => FakeHub.Refuse(answer, $"The key {SourceKey} is wrong");
        await using var plugin = await StartAsync();

        var failure = await Assert.ThrowsAsync<RpcException>(() => UploadAsync(plugin, TestedPlugin.Sbom));

        Assert.Equal(expected, failure.StatusCode);
        Assert.Contains(reason, failure.Status.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(_log.All, x => x.Contains(SourceKey, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("pkg:deb/ubuntu/quill@2.0-1?arch=amd64&distro=ubuntu-24.04", "ubuntu-24.04 quill 2.0-1")]
    [InlineData("pkg:deb/ubuntu/quill@2.0-1?arch=source&distro=ubuntu-24.04", "ubuntu-24.04 quill 2.0-1")]
    [InlineData("pkg:deb/ubuntu/quill-bin@1%3A2.0-1?arch=amd64&distro=ubuntu-24.04&upstream=quill%402.0-1", "ubuntu-24.04 quill 2.0-1")]
    [InlineData("pkg:deb/ubuntu/quill-bin@2.0-1?distro=ubuntu-24.04&upstream=quill", "ubuntu-24.04 quill 2.0-1")]
    [InlineData("pkg:apk/alpine/quill-libs@2.0-r1?arch=x86_64&distro=alpine-3.17.0&upstream=quill", "alpine-3.17.0 quill 2.0-r1")]
    // Nothing is guessed
    [InlineData("pkg:apk/alpine/quill-libs@2.0-r1?distro=ubuntu-24.04&upstream=quill", null)]
    [InlineData("pkg:deb/ubuntu/quill-bin@2.0-1?distro=ubuntu-24.04&upstream=quill%40", null)]
    [InlineData("pkg:deb/ubuntu/quill@2.0-1?arch=amd64", null)]
    [InlineData("pkg:deb/ubuntu/quill@2.0-1?distro=debian-13", null)]
    [InlineData("pkg:rpm/redhat/quill@2.0-1?distro=rhel-9.7", null)]
    public async Task AFindingHasTheSourceOfItsPackage(string purl, string? expected)
    {
        _source.AddFinding(_shop, _source.AddComponent(_shop, "quill", "2.0-1", purl), "CVE-2026-9");
        await using var plugin = await StartAsync();

        var source = (await ReadFindingAsync(plugin)).SourcePackage;

        Assert.Equal(expected, source == null ? null : $"{source.Release} {source.Name} {source.Version}");
    }

    [Theory]
    [InlineData(".net:11.0.0:rc1", null, null, true)]
    [InlineData(".net:11.0.0:preview7,.net:11.0.0:rc2,.net:10.0.0:*,asp.net_core:11.0.0:*", null, null, true)]
    [InlineData(".net:11.0.0:rc1,.net:11.0.0:*", null, null, false)]
    [InlineData(".net:11.0.0:rc1,.net:11.0.0:sp1", null, null, false)]
    // No preview at all
    [InlineData(".net:10.0.0:*", null, null, false)]
    // A range before the final version, and three that contain it
    [InlineData(".net:11.0.0:rc1,.net:*:*", "10.0.0", "10.0.15", true)]
    [InlineData(".net:11.0.0:rc1,.net:*:*", "11.0.0", "11.0.2", false)]
    [InlineData(".net:11.0.0:rc1,.net:*:*", null, "12.0.0", false)]
    [InlineData(".net:11.0.0:rc1,.net:*:*", "10.0.0", "unknown", false)]
    // The same version with fewer or more parts
    [InlineData(".net:11.0.0:rc1,.net:11.0:*", null, null, false)]
    [InlineData(".net:11.0.0:rc1,.net:11.0.0.0:*", null, null, false)]
    [InlineData(".net:11.0.0:rc1,.net:*:*", "11.0.0.0", "11.0.2", false)]
    [InlineData(".net:11.0.0:rc1,.net:*:*", "10.0.0", "11.0", true)]
    public async Task OnlyPreviewsAreNamedOnlyWhenNothingContainsTheFinalVersion(string products, string? start, string? end, bool expected)
    {
        AddRuntime("11.0.0");
        _source.Affected["CVE-2026-9"] = [.. products.Split(',').Select(x => x.Contains(":*:", StringComparison.Ordinal)
            ? new JsonObject { ["identityType"] = "CPE", ["identity"] = $"cpe:2.3:a:microsoft:{x}:*:*:*:*:*:*", ["versionType"] = "RANGE", ["versionStartIncluding"] = start, ["versionEndExcluding"] = end }
            : new JsonObject { ["identityType"] = "CPE", ["identity"] = $"cpe:2.3:a:microsoft:{x}:*:*:*:*:*:*", ["versionType"] = "EXACT", ["version"] = x.Split(':')[1] })];
        await using var plugin = await StartAsync();

        var finding = await ReadFindingAsync(plugin);

        Assert.True(finding.HasHasOnlyPreviews);
        Assert.Equal(expected, finding.HasOnlyPreviews);
        // Read once for a while
        await ReadFindingAsync(plugin);
        Assert.Single(_source.Paths, x => x.StartsWith("/v1/vulnerability/source/NVD/vuln/CVE-2026-9", StringComparison.Ordinal));
    }

    [Fact]
    public void ARangeCanIncludeItsEndWithFewerParts() => Assert.False(PreviewReader.HasOnlyPreviews(
        [
            new() { ["identityType"] = "CPE", ["identity"] = "cpe:2.3:a:microsoft:.net:11.0.0:rc1:*:*:*:*:*:*", ["versionType"] = "EXACT" },
            new() { ["identityType"] = "CPE", ["identity"] = "cpe:2.3:a:microsoft:.net:*:*:*:*:*:*:*:*", ["versionType"] = "RANGE", ["versionStartIncluding"] = "10.0.0", ["versionEndIncluding"] = "11.0" },
        ],
        "cpe:2.3:a:microsoft:.net:11.0.0:*:*:*:*:*:*:*"));

    [Theory]
    [InlineData("11.0.1", true)]
    [InlineData("11.0.0", false)]
    public async Task WhatNobodyLookedAtIsMissing(string version, bool isKnown)
    {
        AddRuntime(version);
        if (isKnown)
        {
            _source.Affected["CVE-2026-9"] = [];
        }

        await using var plugin = await StartAsync();

        // A later version is not asked for, and an entry that cannot be read is no failure
        Assert.False((await ReadFindingAsync(plugin)).HasHasOnlyPreviews);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    // The answer of a version without this address, or of a key without the right
    [InlineData(null, false)]
    public async Task ANoAboutAttackersNeedsTheirList(bool? isLoaded, bool isKnown)
    {
        _source.AddFinding(_shop, _library, "CVE-2026-9");
        _source.KnowsExploited = isLoaded == true;
        if (isLoaded == null)
        {
            _source.Override = x => x.RequestUri!.AbsolutePath.StartsWith("/api/v2/", StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.NotFound) : null;
        }

        await using var plugin = await StartAsync();
        var parts = await TestedPlugin.ReadAsync(plugin.Findings.GetFindings(new FindingsRequest { PluginId = Id }, TestedPlugin.Headers()));

        var found = parts.Select(x => x.Vulnerability).OfType<V1.Vulnerability>().ToDictionary(x => x.Number);
        Assert.Equal((isKnown, false), (found["CVE-2026-9"].HasIsExploited, found["CVE-2026-9"].IsExploited));
        // A "yes" is true in any case
        Assert.True(found["CVE-2026-1"].IsExploited);
        Assert.Equal(isKnown, !_log.All.Any(x => x.Contains("was not read completely", StringComparison.Ordinal)));
        // Loaded in between, the list says nothing about an answer from before
        var paths = _source.Paths.ToList();
        Assert.True(paths.FindIndex(x => x.EndsWith("/kev-assertions", StringComparison.Ordinal)) < paths.FindIndex(x => x.StartsWith("/v1/finding", StringComparison.Ordinal)));
    }

    private void AddRuntime(string version)
    {
        var component = _source.AddComponent(_shop, "Example.Runtime", version, $"pkg:nuget/Example.Runtime@{version}");
        component["cpe"] = $"cpe:2.3:a:microsoft:.net:{version}:*:*:*:*:*:*:*";
        _source.AddFinding(_shop, component, "CVE-2026-9");
    }

    private static async Task<V1.Finding> ReadFindingAsync(TestedPlugin plugin) =>
        (await TestedPlugin.ReadAsync(plugin.Findings.GetFindings(new FindingsRequest { PluginId = Id }, TestedPlugin.Headers()))).Select(x => x.Finding).OfType<V1.Finding>().Single(x => x.VulnerabilityId == "NVD/CVE-2026-9");

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge)]
    public async Task ARefusedSbomHasTheReasonWithoutTheKeyAndTheAddress(HttpStatusCode answer)
    {
        _source.Override = _ => FakeHub.Refuse(answer, $"The schema is wrong, says {Address} to {SourceKey}");
        await using var plugin = await StartAsync();

        var result = await UploadAsync(plugin, TestedPlugin.Sbom);

        Assert.Empty(result.UploadId);
        Assert.Contains($"error {(int)answer}. The schema is wrong", result.Refusal, StringComparison.Ordinal);
        Assert.DoesNotContain("internal.example.com", result.Refusal, StringComparison.Ordinal);
        Assert.DoesNotContain(SourceKey, result.Refusal + string.Join('\n', _log.All), StringComparison.Ordinal);
        Assert.Contains(_log.All, x => x.Contains("The schema is wrong", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ALargeSbomPassesAndOneOverTheLimitDoesNot()
    {
        // More than the usual limits of a message and of a request
        var large = new byte[40_000_000];
        Array.Fill(large, (byte)' ');
        TestedPlugin.Sbom.CopyTo(large, 0);
        await using var plugin = await StartAsync();

        Assert.NotEmpty((await UploadAsync(plugin, large)).UploadId);
        Assert.Equal(large.Length, Assert.Single(_source.Server.Uploads).Length);

        var failure = await Assert.ThrowsAsync<RpcException>(() => UploadAsync(plugin, new byte[SbomUpload.MaximumSize + 1]));
        Assert.Equal(StatusCode.InvalidArgument, failure.StatusCode);
        Assert.Single(_source.Server.Uploads);
    }

    [Theory]
    [InlineData("PENDING", UploadState.Running)]
    [InlineData("FAILED", UploadState.Failed)]
    [InlineData("NEW", UploadState.Running)]
    [InlineData(null, UploadState.Unspecified)]
    public async Task AnImportCountsOnlyWhenDependencyTrackSaysThatItIsDone(string? answer, UploadState expected)
    {
        _source.Server.ImportStates.Clear();
        _source.Server.ImportStates.Enqueue(answer);
        await using var plugin = await StartAsync();

        var state = await plugin.Inventory.GetUploadAsync(new UploadStateRequest { PluginId = Id, UploadId = FakeDependencyTrack.Token.ToString() }, TestedPlugin.Headers(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(expected, state.State);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Conflict)]
    public async Task ABuildThatCannotBeMarkedSaysWhyAndKeepsItsTags(HttpStatusCode answer)
    {
        _source.Override = x => x.Method == HttpMethod.Patch ? FakeHub.Refuse(answer, $"It has active children, {SourceKey}") : null;
        await using var plugin = await StartAsync();

        var result = await MarkAsync(plugin);

        Assert.Contains("It has active children", result.Refusal, StringComparison.Ordinal);
        Assert.DoesNotContain(SourceKey, result.Refusal + string.Join('\n', _log.All), StringComparison.Ordinal);
        Assert.Contains("other", FakeDependencyTrack.GetTags(_shop));
    }

    [Fact]
    public async Task AMarkKeepsTheOtherTagsAndNeedsItsPermission()
    {
        await using var plugin = await StartAsync();

        Assert.Empty((await MarkAsync(plugin)).Refusal);
        Assert.Equal(["line:1.4", "other", "env:south/test"], FakeDependencyTrack.GetTags(_shop));

        _source.Override = x => x.Method == HttpMethod.Patch ? FakeHub.Refuse(HttpStatusCode.Forbidden) : null;
        var failure = await Assert.ThrowsAsync<RpcException>(() => MarkAsync(plugin));
        Assert.Contains("PORTFOLIO_MANAGEMENT_UPDATE", failure.Status.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AComponentSaysWhetherItIsIdentified()
    {
        await using var plugin = await StartAsync();

        var components = (await TestedPlugin.ReadAsync(plugin.Inventory.GetComponents(new ComponentsRequest { PluginId = Id, BuildId = FakeHub.GetId(_shop).ToString() }, TestedPlugin.Headers()))).Select(x => x.Component).OfType<Plugins.V1.BuildComponent>().ToList();

        Assert.Equal([(Purl, true), ("", false)], components.Select(x => (x.Component.Purl, x.IsIdentified)));
    }

    /// <summary>Dependency-Track sorts only by name and version when nobody says how.</summary>
    [Fact]
    public async Task ComponentsWithTheSameNameAndVersionAreAllRead()
    {
        var before = _source.Server.Components[FakeHub.GetId(_shop)].Count;
        for (var i = before; i < 201; i++)
        {
            _source.AddComponent(_shop, "Twin", "1.0.0", $"pkg:nuget/Twin{i}@1.0.0");
        }

        await using var plugin = await StartAsync();

        var components = (await TestedPlugin.ReadAsync(plugin.Inventory.GetComponents(new ComponentsRequest { PluginId = Id, BuildId = FakeHub.GetId(_shop).ToString() }, TestedPlugin.Headers()))).Select(x => x.Component).OfType<Plugins.V1.BuildComponent>().ToList();

        Assert.Equal(201, components.Count);
        Assert.Equal(201 - before, components.Where(x => x.Component.Name == "Twin").Select(x => x.Component.Purl).Distinct().Count());
    }

    /// <summary>The support dates are found with them.</summary>
    [Fact]
    public async Task AComponentSaysWhetherItIsAnOperatingSystemAndItsCpeName()
    {
        const string Cpe = "cpe:2.3:o:canonical:ubuntu_linux:24.04:*:*:*:*:*:*:*";
        var os = _source.AddComponent(_shop, "ubuntu", "24.04", null);
        (os["classifier"], os["cpe"]) = ("OPERATING_SYSTEM", Cpe);
        await using var plugin = await StartAsync();

        var components = (await TestedPlugin.ReadAsync(plugin.Inventory.GetComponents(new ComponentsRequest { PluginId = Id, BuildId = FakeHub.GetId(_shop).ToString() }, TestedPlugin.Headers()))).Select(x => x.Component).OfType<Plugins.V1.BuildComponent>().ToList();

        Assert.Equal(["ubuntu"], components.Where(x => x.IsOperatingSystem).Select(x => x.Component.Name));
        Assert.Equal([Cpe], components.Where(x => x.Cpe.Length > 0).Select(x => x.Cpe));
    }

    [Fact]
    public async Task ASearchWithTooManyResultsSaysOnlyHowMany()
    {
        _source.AddComponent(_shop, "Example.Yaml", "1.0.0", "pkg:nuget/Example.Yaml@1.0.0");
        await using var plugin = await StartAsync();

        var parts = await TestedPlugin.ReadAsync(plugin.Inventory.FindComponents(new ComponentSearchRequest { PluginId = Id, Text = "example", Limit = 1 }, TestedPlugin.Headers()));

        Assert.Equal(2, Assert.Single(parts).Total);
    }

    [Fact]
    public async Task AVulnerabilityIsFoundUnderItsOtherNumberAndInObsoleteBuilds()
    {
        var old = _source.AddBuild("CONTAINER", "registry.example.com/shop", "1.3.0", active: false);
        _source.Vulnerabilities["GITHUB/GHSA-aaaa-bbbb-cccc"] = ([new JsonObject { ["cveId"] = "CVE-2026-1", ["ghsaId"] = "GHSA-aaaa-bbbb-cccc" }], [old]);
        await using var plugin = await StartAsync();

        var affected = await plugin.Findings.FindVulnerabilityAsync(new VulnerabilityRequest { PluginId = Id, Number = "CVE-2026-1" }, TestedPlugin.Headers(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(["CVE-2026-1", "GHSA-aaaa-bbbb-cccc"], affected.Numbers);
        Assert.Equal(new[] { FakeHub.GetId(_shop).ToString(), FakeHub.GetId(old).ToString() }.Order(), affected.BuildIds.Order());
    }

    [Theory]
    [InlineData("CVE-2026-5")]
    [InlineData("cve-2026-5")]
    [InlineData("UBUNTU-CVE-2026-5")]
    [InlineData("alpine-cve-2026-5")]
    // Linked to the CVE number only
    [InlineData("GHSA-aaaa-bbbb-dddd")]
    public async Task AVulnerabilityOfADistributionIsFoundUnderEachNumber(string number)
    {
        var server = _source.AddBuild("DEVICE", "web-01", "1");
        var container = _source.AddBuild("CONTAINER", "registry.example.com/small", "1");
        _source.Vulnerabilities["NVD/CVE-2026-5"] = ([new JsonObject { ["cveId"] = "CVE-2026-5", ["ghsaId"] = "GHSA-aaaa-bbbb-dddd" }], [_shop]);
        _source.Vulnerabilities["GITHUB/GHSA-aaaa-bbbb-dddd"] = ([new JsonObject { ["cveId"] = "CVE-2026-5", ["ghsaId"] = "GHSA-aaaa-bbbb-dddd" }], []);
        // As Dependency-Track 5.2.3 has them: without another number
        _source.Vulnerabilities["OSV/UBUNTU-CVE-2026-5"] = ([], [server]);
        _source.Vulnerabilities["OSV/ALPINE-CVE-2026-5"] = ([], [container]);
        await using var plugin = await StartAsync();

        var affected = await plugin.Findings.FindVulnerabilityAsync(new VulnerabilityRequest { PluginId = Id, Number = number }, TestedPlugin.Headers(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(new[] { _shop, server, container }.Select(x => FakeHub.GetId(x).ToString()).Order(), affected.BuildIds.Order());
        // Debian has none, so nobody says it
        Assert.Equal(["ALPINE-CVE-2026-5", "CVE-2026-5", "GHSA-aaaa-bbbb-dddd", "UBUNTU-CVE-2026-5"], affected.Numbers.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ANumberThatADistributionDoesNotHaveIsNotNamed()
    {
        await using var plugin = await StartAsync();

        var affected = await plugin.Findings.FindVulnerabilityAsync(new VulnerabilityRequest { PluginId = Id, Number = "DEBIAN-CVE-2026-1" }, TestedPlugin.Headers(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(["CVE-2026-1", "GHSA-aaaa-bbbb-cccc"], affected.Numbers.Order(StringComparer.Ordinal));
        Assert.Equal([FakeHub.GetId(_shop).ToString()], affected.BuildIds);
    }

    [Fact]
    public async Task ANumberThatNobodyHasIsNotKnown()
    {
        await using var plugin = await StartAsync();

        var affected = await plugin.Findings.FindVulnerabilityAsync(new VulnerabilityRequest { PluginId = Id, Number = "CVE-2026-404" }, TestedPlugin.Headers(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(affected.IsKnown);
        Assert.Empty(affected.Numbers);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    // Dependency-Track does not have the CVE number, so its "no" for the other one says nothing
    [InlineData(null, false, false)]
    public async Task AttackersUseTheCveNumberOfADistribution(bool? isAttacked, bool isKnown, bool expected)
    {
        if (isAttacked is { } value)
        {
            _source.Attacked["CVE-2026-5"] = value;
            _source.Likelihoods["CVE-2026-5"] = 0.25;
        }

        _source.AddFinding(_shop, _library, "DEBIAN-CVE-2026-5", source: "OSV");
        await using var plugin = await StartAsync();

        var found = (await GetFindingsAsync(plugin)).Select(x => x.Vulnerability).OfType<V1.Vulnerability>().Single(x => x.Number == "DEBIAN-CVE-2026-5");
        Assert.Equal((isKnown, expected), (found.HasIsExploited, found.IsExploited));
        Assert.Equal((isKnown, isKnown ? 0.25 : 0), (found.HasLikelihood, found.Likelihood));
        Assert.Equal(["DEBIAN-CVE-2026-5", "CVE-2026-5"], found.Numbers);

        await GetFindingsAsync(plugin);
        Assert.Single(_source.Paths, x => x.EndsWith("/NVD/vuln/CVE-2026-5", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WhenAttackersCannotBeAskedNobodySaysNo()
    {
        for (var i = 10; i < 60; i++)
        {
            _source.AddFinding(_shop, _library, $"UBUNTU-CVE-2026-{i}", source: "OSV");
        }

        _source.Override = x => x.RequestUri!.AbsolutePath.Contains("/NVD/vuln/", StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.InternalServerError) : null;
        await using var plugin = await StartAsync();

        var parts = await GetFindingsAsync(plugin);

        Assert.All(parts.Select(x => x.Vulnerability).OfType<V1.Vulnerability>().Where(x => x.Source == "OSV"), x => Assert.Equal((false, false), (x.HasIsExploited, x.HasLikelihood)));
        Assert.Equal(50, parts.Count(x => x.Vulnerability?.Source == "OSV"));
        // Asked again soon, and not once for each number now
        Assert.Equal(TimeSpan.Zero, Assert.Single(parts, x => x.Validity != null).Validity.ValidFor.ToTimeSpan());
        Assert.Single(parts, x => x.Problem.Contains("attackers", StringComparison.Ordinal));
        Assert.InRange(_source.Paths.Count(x => x.Contains("/NVD/vuln/", StringComparison.Ordinal)), 1, 10);
    }

    [Fact]
    public async Task AttackersAreNotForgottenWhenTheirListCannotBeAsked()
    {
        _source.Attacked["CVE-2026-5"] = true;
        _source.AddFinding(_shop, _library, "UBUNTU-CVE-2026-5", source: "OSV");
        _source.AddFinding(_shop, _library, "CVE-2026-9");
        await using var plugin = await StartAsync();
        Assert.DoesNotContain(await GetFindingsAsync(plugin), x => x.Problem.Length > 0);

        _source.Override = x => x.RequestUri!.AbsolutePath.EndsWith("/kev-assertions", StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.InternalServerError) : null;
        var parts = await GetFindingsAsync(plugin);

        var found = parts.Select(x => x.Vulnerability).OfType<V1.Vulnerability>().ToDictionary(x => x.Number);
        Assert.True(found["UBUNTU-CVE-2026-5"].IsExploited);
        Assert.False(found["CVE-2026-9"].HasIsExploited);
        Assert.Single(parts, x => x.Problem.Contains("attackers", StringComparison.Ordinal));
        Assert.Equal(TimeSpan.Zero, Assert.Single(parts, x => x.Validity != null).Validity.ValidFor.ToTimeSpan());
    }

    /// <summary>Another list, so it does not wait for the one of what attackers use.</summary>
    [Fact]
    public async Task TheLikelihoodIsKnownWithoutTheListOfWhatAttackersUse()
    {
        _source.KnowsExploited = false;
        _source.Attacked["CVE-2026-5"] = false;
        _source.Likelihoods["CVE-2026-5"] = 0.25;
        _source.AddFinding(_shop, _library, "UBUNTU-CVE-2026-5", source: "OSV");
        await using var plugin = await StartAsync();
        async Task<V1.Vulnerability> ReadAsync() => (await GetFindingsAsync(plugin)).Select(x => x.Vulnerability).OfType<V1.Vulnerability>().Single(x => x.Number == "UBUNTU-CVE-2026-5");

        var found = await ReadAsync();
        Assert.Equal((false, 0.25), (found.HasIsExploited, found.Likelihood));

        // As soon as it is loaded, and not an hour later
        _source.KnowsExploited = true;
        _source.Attacked["CVE-2026-5"] = true;
        found = await ReadAsync();
        Assert.Equal((true, 0.25), (found.IsExploited, found.Likelihood));
    }

    [Fact]
    public async Task AnOldAnswerAboutAttackersHelpsWhenDependencyTrackDoesNotAnswer()
    {
        var time = new ManualTime();
        using var client = new HttpClient(_source, disposeHandler: false);
        var tracker = new DependencyTrackClient(client, new Uri(Address), SourceKey);
        var reader = new CveReader(tracker, time, Microsoft.Extensions.Logging.Abstractions.NullLogger<CveReader>.Instance);
        for (var i = 10; i < 30; i++)
        {
            _source.AddFinding(_shop, _library, $"UBUNTU-CVE-2026-{i}", source: "OSV");
            _source.Attacked[$"CVE-2026-{i}"] = i == 10;
            _source.Likelihoods[$"CVE-2026-{i}"] = 0.5;
        }

        var findings = await FindingReader.ReadFindingsAsync(tracker, TestContext.Current.CancellationToken);
        int CountRequests() => _source.Paths.Count(x => x.Contains("/NVD/vuln/", StringComparison.Ordinal));
        async Task<(int Yes, int No, bool IsComplete)> ReadAsync(bool knowsExploited = true)
        {
            var (answers, isComplete) = await reader.ReadAsync(findings, knowsExploited, TestContext.Current.CancellationToken);
            var own = answers.Where(x => x.Key != "CVE-2026-1").ToList();
            Assert.All(own, x => Assert.Equal(0.5, x.Value.Likelihood));
            return (own.Count(x => x.Value.IsExploited == true), own.Count(x => x.Value.IsExploited == false), isComplete);
        }

        Assert.Equal((1, 19, true), await ReadAsync());
        Assert.Equal(20, CountRequests());

        // One problem does not hide the others, and many are not waited for
        _source.Override = x => x.RequestUri!.AbsolutePath.Contains("/NVD/vuln/", StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.InternalServerError) : null;
        time.Now += CveReader.Lifetime;
        Assert.Equal((1, 19, true), await ReadAsync());
        Assert.InRange(CountRequests(), 23, 27);

        // What attackers used once is not forgotten. A "no" can be wrong after a day
        time.Now += CveReader.MaximumAge;
        Assert.Equal((1, 0, false), await ReadAsync());

        _source.Override = _ => null;
        _source.Attacked["CVE-2026-11"] = true;
        Assert.Equal((2, 18, true), await ReadAsync());

        // The list is gone, for example after a restore
        _source.Attacked["CVE-2026-10"] = false;
        time.Now += CveReader.Lifetime;
        Assert.Equal((2, 0, true), await ReadAsync(knowsExploited: false));

        // It is back, and the records cannot be read
        _source.Override = x => x.RequestUri!.AbsolutePath.Contains("/NVD/vuln/", StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.InternalServerError) : null;
        Assert.Equal((2, 0, false), await ReadAsync());
        _source.Override = _ => null;
        Assert.Equal((1, 19, true), await ReadAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnotherSourceOfTheSameProblemKnowsAboutAttackers(bool isExploited)
    {
        // Nobody is asked, so a missing CVE number in NVD does not make it unknown
        _source.AddFinding(_shop, _library, "GHSA-aaaa-bbbb-eeee", source: "GITHUB", alias: new JsonObject { ["cveId"] = "CVE-2026-5", ["ghsaId"] = "GHSA-aaaa-bbbb-eeee" }, isExploited: isExploited, likelihood: 0.75);
        _source.AddFinding(_shop, _library, "ALPINE-CVE-2026-5", source: "OSV");
        await using var plugin = await StartAsync();

        var found = (await GetFindingsAsync(plugin)).Select(x => x.Vulnerability).OfType<V1.Vulnerability>().Single(x => x.Number == "ALPINE-CVE-2026-5");

        Assert.Equal((true, isExploited, 0.75), (found.HasIsExploited, found.IsExploited, found.Likelihood));
        Assert.DoesNotContain(_source.Paths, x => x.EndsWith("/NVD/vuln/CVE-2026-5", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AVulnerabilityIsSentOnceForAllItsFindings()
    {
        await using var plugin = await StartAsync();

        var parts = await GetFindingsAsync(plugin);

        var vulnerability = Assert.Single(parts, x => x.Vulnerability != null).Vulnerability;
        Assert.Equal((Severity.Critical, 9.8), (vulnerability.Severity, vulnerability.Score));
        Assert.Equal((true, 0.25), (vulnerability.IsExploited, vulnerability.Likelihood));
        Assert.Equal(["CVE-2026-1", "GHSA-aaaa-bbbb-cccc"], vulnerability.Numbers);
        Assert.Equal(2, parts.Count(x => x.Finding?.VulnerabilityId == vulnerability.Id));
    }

    [Fact]
    public async Task NobodyLookedIsNotNothingFound()
    {
        var clean = _source.AddBuild("APPLICATION", "clean", "1");
        var waiting = _source.AddBuild("APPLICATION", "waiting", "1");
        waiting.Remove("lastVulnerabilityAnalysis");
        var obsolete = _source.AddBuild("APPLICATION", "obsolete", "1", active: false);
        var failed = _source.AddBuild("APPLICATION", "failed", "1");
        failed.Remove("lastBomImport");
        await using var plugin = await StartAsync();

        var results = (await GetFindingsAsync(plugin)).Where(x => x.Build != null).ToDictionary(x => x.Build.BuildId, x => x.Build);

        Assert.Equal(Outcome.Checked, results[FakeHub.GetId(clean).ToString()].Outcome);
        Assert.Contains("not checked yet", results[FakeHub.GetId(waiting).ToString()].Reason, StringComparison.Ordinal);
        Assert.Contains("obsolete", results[FakeHub.GetId(obsolete).ToString()].Reason, StringComparison.Ordinal);
        Assert.Contains("no SBOM", results[FakeHub.GetId(failed).ToString()].Reason, StringComparison.Ordinal);
    }

    /// <summary>Otherwise everything looks safe when Dependency-Track has no vulnerabilities to compare with.</summary>
    [Fact]
    public async Task ASourceThatDependencyTrackCouldNotLoadIsReported()
    {
        _source.AddFinding(_shop, _library, "CVE-2026-9");
        await using var plugin = await StartAsync();
        Assert.DoesNotContain(await GetFindingsAsync(plugin), x => x.HasProblem || (x.Failure != null));

        _source.Loads["nvd"] = ("FAILED", true);
        // Somebody switched it off after it failed
        _source.Loads["github"] = ("FAILED", false);
        var parts = await GetFindingsAsync(plugin);

        // The pages would count as incomplete until the next night
        Assert.DoesNotContain(parts, x => x.HasProblem);
        var failure = Assert.Single(parts, x => x.Failure != null).Failure;
        Assert.Equal(("NVD", SourceFailureKind.NotLoaded, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)), (failure.Source, failure.Kind, failure.AttemptedAt.ToDateTime()));
        Assert.DoesNotContain("invented.example.com", string.Join(' ', parts), StringComparison.Ordinal);
        // It passes only with the next load, so there is no reason to ask more often
        Assert.Equal(PluginWebHost.Validity, Assert.Single(parts, x => x.Validity != null).Validity.ValidFor.ToTimeSpan());
        Assert.Contains(parts, x => x.Finding != null);

        // The next one is running, or Dependency-Track forgot it. The data is still missing
        async Task<string> GetFailedAsync() => string.Join(' ', (await GetFindingsAsync(plugin)).Where(x => x.Failure != null).Select(x => x.Failure.Source));
        _source.Loads["nvd"] = ("RUNNING", true);
        Assert.Equal("NVD", await GetFailedAsync());
        _source.Loads["nvd"] = (null, true);
        _source.Loads["github"] = ("FAILED", true);
        Assert.Equal("GITHUB NVD", await GetFailedAsync());

        // One that cannot be asked does not hide the others
        _source.Override = x => x.RequestUri!.AbsolutePath.Contains("/vuln-data-sources/osv/", StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.InternalServerError) : null;
        Assert.Equal("GITHUB NVD", await GetFailedAsync());

        _source.Loads["nvd"] = ("COMPLETED", true);
        _source.Loads["github"] = ("RUNNING", false);
        Assert.Equal("", await GetFailedAsync());
    }

    [Fact]
    public async Task TheReasonOfAFailedLoadIsInTheLogWithoutSecrets()
    {
        _source.Loads["nvd"] = ("FAILED", true);
        _source.LoadFailure = $"404 for https://grace:p@ss@mirror.example.com with {SourceKey}\nnext {new string('x', 1000)}";
        // It is known, also when nobody knows whether it is still on
        _source.Override = x => x.RequestUri!.AbsolutePath.EndsWith("/config", StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.InternalServerError) : null;
        await using var plugin = await StartAsync();

        Assert.Equal("NVD", Assert.Single(await GetFindingsAsync(plugin), x => x.Failure != null).Failure.Source);

        var line = Assert.Single(_log.All, x => x.Contains("could not load nvd:", StringComparison.Ordinal));
        Assert.Contains("404 for https://(hidden)@mirror.example.com with ", line, StringComparison.Ordinal);
        Assert.DoesNotContain("ss@", line, StringComparison.Ordinal);
        Assert.DoesNotContain(SourceKey, line, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', line);
        Assert.InRange(line.Length, 1, 700);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task WithoutTheStateOfTheLoadsTheFindingsAreStillComplete(HttpStatusCode answer)
    {
        _source.AddFinding(_shop, _library, "CVE-2026-9");
        _source.Loads["nvd"] = ("FAILED", true);
        _source.Override = x => x.RequestUri!.AbsolutePath.Contains("vuln-data-source", StringComparison.Ordinal) ? FakeHub.Refuse(answer) : null;
        await using var plugin = await StartAsync();

        var parts = await GetFindingsAsync(plugin);

        Assert.Contains(parts, x => x.Finding != null);
        Assert.DoesNotContain(parts, x => x.HasProblem || (x.Failure != null));
    }

    [Fact]
    public async Task WhatWasNotCheckedIsReportedAndItsFailureIsSaid()
    {
        _source.AddViolation(_shop, _library, "Not checked: no vulnerability data for this type");
        _source.AddViolation(_shop, _library, "Another policy");
        await using var plugin = await StartAsync();

        Assert.Equal(Purl, Assert.Single(await GetFindingsAsync(plugin), x => x.Unchecked != null).Unchecked.Component.Purl);

        _source.Override = x => x.RequestUri!.AbsolutePath.EndsWith("/violation", StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.Forbidden) : null;
        var parts = await GetFindingsAsync(plugin);

        Assert.Contains("VIEW_POLICY_VIOLATION", Assert.Single(parts, x => x.HasProblem).Problem, StringComparison.Ordinal);
        Assert.All(parts.Where(x => x.Build != null), x => Assert.False(x.Build.KnowsUnchecked));
        Assert.Contains(parts, x => x.Finding != null);
        var failure = Assert.Single(parts, x => x.Failure != null).Failure;
        Assert.Equal(("Dependency-Track", SourceFailureKind.HttpStatus, 403), (failure.Source, failure.Kind, failure.HttpStatus));
    }

    [Fact]
    public async Task ABuildAddedDuringTheReadingIsSaid()
    {
        var late = _source.AddBuild("APPLICATION", "late", "1");
        _source.AddFinding(late, _source.AddComponent(late, "log", "1", null), "CVE-2026-2");
        _source.Server.Projects.Remove(late);
        await using var plugin = await StartAsync();

        var parts = await GetFindingsAsync(plugin);

        Assert.StartsWith("The vulnerabilities of 1 new build are missing", Assert.Single(parts, x => x.HasProblem).Problem, StringComparison.Ordinal);
        Assert.DoesNotContain(parts, x => (x.Failure != null) || (x.Finding?.BuildId == FakeHub.GetId(late).ToString()));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, StatusCode.FailedPrecondition, "does not accept the API key")]
    [InlineData(HttpStatusCode.Forbidden, StatusCode.FailedPrecondition, "VIEW_VULNERABILITY")]
    [InlineData(HttpStatusCode.ServiceUnavailable, StatusCode.Unavailable, "error 503")]
    public async Task AFailureSaysWhatToDoAndTheLogHasNoKey(HttpStatusCode answer, StatusCode expected, string reason)
    {
        _source.Override = x => x.RequestUri!.AbsolutePath.EndsWith("/finding", StringComparison.Ordinal) ? FakeHub.Refuse(answer, $"The key {SourceKey} is wrong") : null;
        await using var plugin = await StartAsync();

        var failure = await Assert.ThrowsAsync<RpcException>(() => GetFindingsAsync(plugin));

        Assert.Equal(expected, failure.StatusCode);
        Assert.Contains(reason, failure.Status.Detail, StringComparison.Ordinal);
        Assert.Contains(_log.All, x => x.Contains($"answered {(int)answer}", StringComparison.Ordinal));
        Assert.DoesNotContain(_log.All, x => x.Contains(SourceKey, StringComparison.Ordinal) || x.Contains(TestedPlugin.Key, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("status", SourceFailureKind.HttpStatus, 503)]
    [InlineData("connection", SourceFailureKind.NameNotFound, null)]
    [InlineData("proxy", SourceFailureKind.Proxy, 403)]
    [InlineData("content", SourceFailureKind.UnusableAnswer, null)]
    public async Task AFailureHasItsCause(string problem, SourceFailureKind kind, int? status)
    {
        _source.Override = x => !x.RequestUri!.AbsolutePath.EndsWith("/finding", StringComparison.Ordinal) ? null : problem switch
        {
            "status" => FakeHub.Refuse(HttpStatusCode.ServiceUnavailable),
            "connection" => throw new HttpRequestException(HttpRequestError.NameResolutionError, "No such host"),
            "proxy" => throw new HttpRequestException(HttpRequestError.ProxyTunnelError, "It refused", null, HttpStatusCode.Forbidden),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>") },
        };
        await using var plugin = await StartAsync();

        var failure = SourceFailures.Read((await Assert.ThrowsAsync<RpcException>(() => GetFindingsAsync(plugin))).Trailers)!;

        Assert.Equal(("Dependency-Track", kind, status), (failure.Source, failure.Kind, failure.HasHttpStatus ? failure.HttpStatus : null));
        Assert.NotNull(failure.AttemptedAt);
        Assert.Null(failure.NextAttemptAt);
    }

    [Fact]
    public void AListThatChangedMeanwhileIsNoFailureOfTheSource() =>
        Assert.Null(PluginWebHost.Explain(new HubException("Only 1 of 2 items could be read.") { IsIncomplete = true }, "Only a part was sent.").Failure);

    [Fact]
    public void WithoutAnAddressItDoesNotStart()
    {
        Assert.Contains("--dependency-track", Assert.Throws<PluginException>(() => PluginWebHost.Create(TestedPlugin.Options)).Message, StringComparison.Ordinal);
    }

    private static Task<UploadResult> UploadAsync(TestedPlugin plugin, byte[] content) => plugin.UploadAsync(new UploadHeader { PluginId = Id, Name = "invented", Version = "1" }, content, TestedPlugin.Headers());

    private async Task<MarkBuildResult> MarkAsync(TestedPlugin plugin) =>
        await plugin.Inventory.MarkBuildAsync(new MarkBuildRequest { PluginId = Id, BuildId = FakeHub.GetId(_shop).ToString(), Environments = { "south/test" }, IsActive = true }, TestedPlugin.Headers());

    private async Task GivenUp()
    {
        while (!_source.IsGivenUp)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        _source.IsGivenUp = false;
        _source.Gate = Task.CompletedTask;
    }

    private static Task<List<FindingsPart>> GetFindingsAsync(TestedPlugin plugin) => TestedPlugin.ReadAsync(plugin.Findings.GetFindings(new FindingsRequest { PluginId = Id }, TestedPlugin.Headers()));
}
