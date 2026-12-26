using System.Net;
using System.Text.Json.Nodes;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yextly.Vardhall.Collector.DependencyTrack;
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
        _source.AddFinding(_shop, _library, "CVE-2026-1", "CRITICAL", 9.8, alias: new JsonObject { ["cveId"] = "CVE-2026-1", ["ghsaId"] = "GHSA-aaaa-bbbb-cccc" });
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

        Assert.Null(builds.Single(x => x.Name == "failed-upload").SbomImportedAt);
    }

    [Fact]
    public async Task AComponentSaysWhetherItIsIdentified()
    {
        await using var plugin = await StartAsync();

        var components = (await TestedPlugin.ReadAsync(plugin.Inventory.GetComponents(new ComponentsRequest { PluginId = Id, BuildId = FakeHub.GetId(_shop).ToString() }, TestedPlugin.Headers()))).Select(x => x.Component).OfType<Plugins.V1.BuildComponent>().ToList();

        Assert.Equal([(Purl, true), ("", false)], components.Select(x => (x.Component.Purl, x.IsIdentified)));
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

    [Fact]
    public async Task AVulnerabilityIsSentOnceForAllItsFindings()
    {
        await using var plugin = await StartAsync();

        var parts = await GetFindingsAsync(plugin);

        var vulnerability = Assert.Single(parts, x => x.Vulnerability != null).Vulnerability;
        Assert.Equal((Severity.Critical, 9.8), (vulnerability.Severity, vulnerability.Score));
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
    }

    [Fact]
    public async Task ABuildAddedDuringTheReadingIsSaid()
    {
        var late = _source.AddBuild("APPLICATION", "late", "1");
        _source.AddFinding(late, _source.AddComponent(late, "log", "1", null), "CVE-2026-2");
        _source.Server.Projects.Remove(late);
        await using var plugin = await StartAsync();

        var parts = await GetFindingsAsync(plugin);

        Assert.StartsWith("1 builds were added", Assert.Single(parts, x => x.HasProblem).Problem, StringComparison.Ordinal);
        Assert.DoesNotContain(parts, x => x.Finding?.BuildId == FakeHub.GetId(late).ToString());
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

    [Fact]
    public void WithoutAnAddressItDoesNotStart()
    {
        Assert.Contains("--dependency-track", Assert.Throws<PluginException>(() => PluginWebHost.Create(TestedPlugin.Options)).Message, StringComparison.Ordinal);
    }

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
