using System.Net;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>Several plugins together, and what is said when one of them fails.</summary>
public sealed class PluginTests : IAsyncLifetime
{
    private const string Quill = "pkg:nuget/Quill@1.0";

    private readonly InventedPlugin _second = new();
    private TestHost? _host;

    private TestHost Host => _host!;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_host != null)
        {
            await _host.DisposeAsync();
        }

        await _second.DisposeAsync();
    }

    [Fact]
    public async Task ASecondPluginOnlyNeedsItsAddress()
    {
        await StartAsync();
        var shop = AddShop();
        _second.AddBuild(shop);
        _second.AddFinding(shop, "CVE-2026-1", "Quill", "1.0", Quill);
        _second.AddFinding(shop, "CVE-2026-2", "Quill", "1.0", Quill);

        var overview = await Host.GetAsync<Overview>("overview");

        Assert.Empty(overview.Problems);
        Assert.Equal(2, overview.Content.FindingsInUse);

        // Both report this one, so it is one finding with two sources
        var both = (await Host.GetAsync<FindingDetail>($"vulnerability?vulnerability=CVE-2026-1&component={Uri.EscapeDataString(Quill)}")).Content;
        Assert.Equal(["Dependency-Track", "Invented scanner"], both.Sources.Select(x => x.Plugin).Order(StringComparer.Ordinal));
        Assert.Equal(new Web.Client.Contracts.Rating(Web.Client.Contracts.Severity.Critical, 9.8), both.Summary.Rating);
        var one = (await Host.GetAsync<FindingDetail>($"vulnerability?vulnerability=CVE-2026-2&component={Uri.EscapeDataString(Quill)}")).Content;
        Assert.Equal("Invented scanner", Assert.Single(one.Sources).Plugin);
    }

    [Fact]
    public async Task APluginThatStopsKeepsItsFindingsWithTheirAge()
    {
        await StartAsync(withSecond: false);
        AddShop();
        Assert.Equal(1, (await Host.GetAsync<Overview>("overview")).Content.FindingsInUse);

        await Host.Plugin.StopAsync();
        Host.Time.Now += TimeSpan.FromHours(3);
        var later = await Host.GetAsync<Overview>("overview");

        Assert.Equal(1, later.Content.FindingsInUse);
        Assert.Equal("Dependency-Track", (await Host.GetAsync<FindingDetail>($"vulnerability?vulnerability=CVE-2026-1&component={Uri.EscapeDataString(Quill)}")).Content.Sources.Single().Plugin);
        Assert.Equal("The builds and vulnerabilities are from 2026-01-01 12:00 UTC, because newer ones could not be read.", Assert.Single(later.Problems));
        Assert.Equal("Dependency-Track: Plugin container 1 cannot be reached.", Assert.Single(later.Details));
        Assert.Equal(Host.Time.Now - TimeSpan.FromHours(3), later.ReadAt);

        var status = Assert.Single((await Host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content);
        Assert.Equal((PluginState.Failed, "Dependency-Track", later.ReadAt), (status.State, status.Name, status.AnsweredAt));
    }

    /// <summary>The rest of the answer is used.</summary>
    [Fact]
    public async Task APluginThatCouldReadOnlyAPartHasOldDataUntilItCanReadAll()
    {
        await StartAsync(withSecond: false);
        AddShop();
        Host.Hub.Override = x => x.RequestUri!.AbsolutePath.EndsWith("/violation", StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.ServiceUnavailable) : null;

        Assert.Equal(1, (await Host.GetAsync<Overview>("overview")).Content.FindingsInUse);
        var status = Assert.Single((await Host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content);

        Assert.Equal(PluginState.OldData, status.State);
        Assert.StartsWith("Which components could not be checked is not known.", status.Reason, StringComparison.Ordinal);
        var failure = Assert.Single(status.Failures);
        Assert.Equal(("Dependency-Track", PluginFailureKind.HttpStatus, 503), (failure.Source, failure.Kind, failure.HttpStatus));
        Assert.False(status.IsAnswerMissing);

        Host.Hub.Override = _ => null;
        Host.Time.Now += HubReader.Lifetime;
        Assert.Equal(PluginState.Working, Assert.Single((await Host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content).State);
    }

    /// <summary>Dependency-Track can need a day until the next try, and the other pages must work until then.</summary>
    [Fact]
    public async Task ASourceThatCouldNotBeLoadedIsOnlyOnThePageOfThePlugins()
    {
        await StartAsync(withSecond: false);
        AddShop();
        Host.Hub.Loads["nvd"] = ("FAILED", true);
        Host.Hub.Loads["osv"] = ("FAILED", true);

        Assert.Empty((await Host.GetAsync<Overview>("overview")).Problems);
        var status = Assert.Single((await Host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content);

        Assert.Equal((PluginState.OldData, "NVD and OSV could not be loaded the last time, so a part of its data can be old or missing."), (status.State, status.Reason));
        Assert.Equal([PluginFailureKind.NotLoaded, PluginFailureKind.NotLoaded], status.Failures.Select(x => x.Kind));

        // It does not hide behind another problem
        Host.Hub.Override = x => x.RequestUri!.AbsolutePath.EndsWith("/violation", StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.ServiceUnavailable) : null;
        Host.Time.Now += HubReader.Lifetime;
        Assert.Matches("could not be checked is not known.*NVD and OSV could not be loaded", Assert.Single((await Host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content).Reason);
    }

    [Fact]
    public async Task AnAnswerThatStopsInTheMiddleIsNotUsed()
    {
        await StartAsync();
        var shop = AddShop();
        _second.AddBuild(shop);
        _second.AddFinding(shop, "CVE-2026-2", "Quill", "1.0", Quill);
        _second.AddFinding(shop, "CVE-2026-3", "Quill", "1.0", Quill);
        Assert.Equal(3, (await Host.GetAsync<Overview>("overview")).Content.FindingsInUse);

        // One of its two findings still arrives
        _second.FailsAfter = 3;
        Host.Time.Now += HubReader.Lifetime;
        var later = await Host.GetAsync<Overview>("overview");

        Assert.Equal(3, later.Content.FindingsInUse);
        Assert.Contains("The vulnerabilities of one source are from 2026-01-01 12:00 UTC", Assert.Single(later.Problems), StringComparison.Ordinal);
        Assert.Equal(Host.Time.Now, later.ReadAt);
    }

    [Fact]
    public async Task NoneIsNotZeroWhileAPluginNeverAnswered()
    {
        await StartAsync();
        var clean = AddShop(isAffected: false);
        _second.FailsAfter = 0;

        var overview = await Host.GetAsync<Overview>("overview");

        Assert.Null(overview.Content.FindingsInUse);
        Assert.Equal("The vulnerabilities of one source are not known, because they could not be read.", Assert.Single(overview.Problems));
        Assert.Equal("Invented scanner: The scanner has a pause.", Assert.Single(overview.Details));
        Assert.Null((await Host.GetAsync<FindingList>("vulnerabilities")).Content.Counts);
        Assert.Null((await Host.GetAsync<IReadOnlyList<EnvironmentSummary>>("environments")).Content.Single().Findings);
        Assert.Null((await Host.GetAsync<ProductList>("products")).Content.Containers.Single().FindingsInUse);
        Assert.Null((await Host.GetAsync<SearchResult>("search?q=quill")).Content.Components.Single().Versions.Single().Vulnerabilities);
        Assert.Equal(CheckResult.Unknown, (await Host.GetAsync<BuildDetail>($"builds/{clean}")).Content.Components.Single().Result);
    }

    [Fact]
    public async Task WhatOnePluginFoundIsShownWhileAnotherNeverAnswered()
    {
        await StartAsync();
        var shop = AddShop();
        _second.FailsAfter = 0;

        Assert.Equal(1, (await Host.GetAsync<Overview>("overview")).Content.FindingsInUse);
        Assert.Equal(CheckResult.Found, (await Host.GetAsync<BuildDetail>($"builds/{shop}")).Content.Components.Single().Result);
    }

    [Fact]
    public async Task ABuildThatAnOldAnswerDoesNotKnowIsNotClean()
    {
        await StartAsync();
        _second.AddBuild(AddShop(isAffected: false));
        Assert.Equal(0, (await Host.GetAsync<Overview>("overview")).Content.FindingsInUse);

        _second.FailsAfter = 0;
        var added = FakeHub.GetId(Host.Hub.AddBuild("CONTAINER", "registry.example.com/later", "1.0", tags: "env:test"));
        Host.Time.Now += HubReader.Lifetime;

        Assert.Null((await Host.GetAsync<Overview>("overview")).Content.FindingsInUse);
        var products = (await Host.GetAsync<ProductList>("products")).Content.Containers;
        Assert.Null(products.Single(x => x.Name.EndsWith("later", StringComparison.Ordinal)).FindingsInUse);
        Assert.Equal(0, products.Single(x => x.Name.EndsWith("shop", StringComparison.Ordinal)).FindingsInUse);
        Assert.NotEqual(Guid.Empty, added);
    }

    [Fact]
    public async Task ABuildThatNobodyLookedAtIsNotClean()
    {
        await StartAsync(withSecond: false);
        Host.Hub.AddBuild("CONTAINER", "registry.example.com/new", "1.0", tags: "env:test").Remove("lastVulnerabilityAnalysis");

        Assert.Null((await Host.GetAsync<Overview>("overview")).Content.FindingsInUse);
        Assert.Null((await Host.GetAsync<ProductList>("products")).Content.Containers.Single().FindingsInUse);
    }

    [Fact]
    public async Task WhatNobodyLookedAtIsNotCountedAsChecked()
    {
        await StartAsync(withSecond: false);
        AddShop(isAffected: true);
        var before = (await Host.GetAsync<Overview>("overview")).Content;
        Assert.Equal((0, false), (before.NotCheckedComponents, before.CanBeMore));

        Host.Hub.AddBuild("CONTAINER", "registry.example.com/new", "1.0", tags: "env:test").Remove("lastVulnerabilityAnalysis");
        Host.Time.Now += HubReader.Lifetime;

        var after = (await Host.GetAsync<Overview>("overview")).Content;
        Assert.Equal((before.FindingsInUse, true, null, null), (after.FindingsInUse, after.CanBeMore, after.NotCheckedComponents, after.NotIdentifiedComponents));
        Assert.True((await Host.GetAsync<FindingList>("vulnerabilities?severity=Low")).Content.CanBeMore);
    }

    [Fact]
    public async Task ANewSbomThatWasNotAnalyzedYetIsNotClean()
    {
        await StartAsync(withSecond: false);
        var build = Host.Hub.AddBuild("CONTAINER", "registry.example.com/new", "1.0", tags: "env:test");
        Host.Hub.AddComponent(build, "Quill", "1.0", "pkg:nuget/Quill@1.0");
        build["lastBomImport"] = build["lastVulnerabilityAnalysis"]!.GetValue<long>() + 1;

        Assert.Null((await Host.GetAsync<Overview>("overview")).Content.FindingsInUse);
        var page = (await Host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(build)}")).Content;
        Assert.Equal((false, CheckResult.NotChecked), (page.IsAnalyzed, page.Components.Single().Result));
    }

    [Fact]
    public async Task AnObsoleteBuildInUseIsNoZero()
    {
        await StartAsync(withSecond: false);
        Host.Hub.AddBuild("CONTAINER", "registry.example.com/old", "1.0", active: false, tags: "env:test");

        Assert.Null((await Host.GetAsync<Overview>("overview")).Content.FindingsInUse);
    }

    /// <summary>The id is only for the address of the page of the platform.</summary>
    [Fact]
    public async Task ABadIdOfAPlatformDoesNotHideTheVulnerabilitiesOfThePlugin()
    {
        _second.Description.Id = "Invented_Scanner";
        _second.Description.Kinds.Add(PluginKind.Platform);
        await StartAsync();
        var shop = AddShop(isAffected: false);
        _second.AddBuild(shop);
        _second.AddFinding(shop, "CVE-2026-9", "Ink", "1.0", "pkg:nuget/Ink@1.0");

        Assert.Equal("CVE-2026-9", Assert.Single((await Host.GetAsync<FindingList>("vulnerabilities?use=InUse")).Content.Items).Vulnerability);
        var status = (await Host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content.Single(x => x.Name == "Invented scanner");
        Assert.Equal([PluginContent.Findings], status.Contents);
        Assert.Contains("The id of a platform", status.Reason, StringComparison.Ordinal);
        Assert.Equal((PluginState.Failed, true, false), (status.State, status.IsAnswerRefused, status.IsAnswerMissing));
    }

    [Fact]
    public async Task AContainerWithoutPluginsDoesNotDisappear()
    {
        _second.IsEmpty = true;
        await StartAsync();
        AddShop(isAffected: false);

        Assert.Null((await Host.GetAsync<Overview>("overview")).Content.FindingsInUse);
        Assert.Contains((await Host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content, x => (x.Name == "Plugin container 2") && (x.State == PluginState.Failed));
    }

    [Fact]
    public async Task AMissingSecureConnectionIsSaid()
    {
        await _second.StartAsync();
        _host = await TestHost.StartWithAsync([_second.Address.Replace("http:", "https:", StringComparison.Ordinal)]);

        Assert.Contains((await Host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content, x => x.Reason?.Contains("There is no secure connection to Plugin container 2.", StringComparison.Ordinal) == true);
    }

    [Theory]
    [InlineData(480)]
    [InlineData(499)]
    public async Task NoPartOfTheKeyIsLeftWhereAMessageIsCut(int start)
    {
        var key = Environment.GetEnvironmentVariable(PluginServer.KeyVariable)!;
        await StartAsync();
        AddShop(isAffected: false);
        _second.FailsAfter = 0;
        _second.Failure = new Status(StatusCode.Unavailable, new string('.', start) + key);

        var reason = (await Host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content.Single(x => x.Name == "Invented scanner").Reason!;

        Assert.DoesNotContain("." + key[..1], reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhatOnePluginCheckedIsChecked()
    {
        await StartAsync();
        var shop = AddShop(isAffected: false);
        var project = Host.Hub.Server.Projects.Single();
        Host.Hub.AddViolation(project, Host.Hub.Server.Components[shop].Single(), "Not checked: invented");

        _second.AddBuild(shop, knowsUnchecked: false);
        Assert.Equal(1, (await Host.GetAsync<Overview>("overview")).Content.NotCheckedComponents);

        _second.Parts.Clear();
        _second.AddBuild(shop, knowsUnchecked: true);
        Host.Time.Now += HubReader.Lifetime;
        Assert.Equal(0, (await Host.GetAsync<Overview>("overview")).Content.NotCheckedComponents);
    }

    [Fact]
    public async Task WhatOnePluginMissesCountsAlsoWhenAnotherSaysNobodyCanKnowIt()
    {
        await StartAsync();
        var shop = AddShop(isAffected: false);
        var project = Host.Hub.Server.Projects.Single();
        var component = Host.Hub.Server.Components[shop].Single();
        Host.Hub.AddViolation(project, component, "No public source: invented");
        _second.AddBuild(shop, knowsUnchecked: true);
        _second.Parts.Add(new FindingsPart { Unchecked = new UncheckedComponent { BuildId = shop.ToString(), IsIdentified = true, Component = new Component { Name = component["name"]!.GetValue<string>(), Version = component["version"]!.GetValue<string>(), Purl = component["purl"]!.GetValue<string>() } } });

        Assert.Equal(1, (await Host.GetAsync<Overview>("overview")).Content.NotCheckedComponents);
    }

    [Fact]
    public async Task APluginWithoutTheSearchForFilesHasNotFailed()
    {
        await _second.StartAsync();
        using var container = new PluginContainer(new Uri(_second.Address), Environment.GetEnvironmentVariable(PluginServer.KeyVariable)!, 1, null!, NullLogger<PluginContainer>.Instance);

        var (items, _) = await container.FindFilesAsync(_second.Description, Quill, 1, TestContext.Current.CancellationToken);

        Assert.Null(items);
    }

    [Fact]
    public async Task AnotherVersionOfTheContractIsNotUsedAndSaid()
    {
        _second.Description.ContractVersion = PluginServer.ContractVersion + 1;
        await StartAsync();
        AddShop(isAffected: false);

        var overview = await Host.GetAsync<Overview>("overview");

        Assert.Null(overview.Content.FindingsInUse);
        Assert.Contains("version 2 of the contract", Assert.Single(overview.Details), StringComparison.Ordinal);
        Assert.Equal(PluginState.NotUsed, (await GetSecondAsync()).State);
        Assert.Equal(0, _second.Requests);
    }

    [Fact]
    public async Task APluginThatSendsNamesOutsideNeedsAPermission()
    {
        _second.Description.SendsNamesOutside = true;
        await StartAsync();
        _second.AddBuild(AddShop(isAffected: false));

        Assert.Equal(0, (await Host.GetAsync<Overview>("overview")).Content.FindingsInUse);
        await Host.SendAsync("api/search?q=CVE-2026-1");

        var status = await GetSecondAsync();
        Assert.Equal(PluginState.NotUsed, status.State);
        Assert.Contains("--allow-names-outside", status.Reason, StringComparison.Ordinal);
        Assert.Equal(0, _second.Requests);
    }

    [Fact]
    public async Task ThePermissionTurnsItOn()
    {
        _second.Description.SendsNamesOutside = true;
        await StartAsync(options: ["--allow-names-outside", "other, invented"]);

        await Host.GetAsync<Overview>("overview");

        Assert.Equal(PluginState.Working, (await GetSecondAsync()).State);
        Assert.Equal(1, _second.Requests);
    }

    [Fact]
    public async Task ASecondPluginWithTheSameIdIsNotUsed()
    {
        _second.Description.Id = "dependency-track";
        await StartAsync();
        AddShop(isAffected: false);

        // It can have found something, so none is not zero
        var overview = await Host.GetAsync<Overview>("overview");
        Assert.Null(overview.Content.FindingsInUse);
        Assert.Equal("The vulnerabilities of one source are missing here, because of a mistake in the settings.", Assert.Single(overview.Problems));
        Assert.Equal("Invented scanner: Another plugin has the same id.", Assert.Single(overview.Details));
        Assert.Equal(PluginState.NotUsed, (await GetSecondAsync()).State);
        Assert.Equal(0, _second.Requests);
    }

    [Theory]
    [InlineData(PluginKind.Lifecycle, "support", "The support dates of one source are missing here")]
    [InlineData(PluginKind.Fixes, "vulnerabilities", "A part of the false alarms is not recognized")]
    public async Task ASecondPluginWithTheSameIdIsSaidOnlyWhereItsDataAreMissing(PluginKind kind, string address, string problem)
    {
        _second.Description.Id = "dependency-track";
        _second.Description.Kinds.Clear();
        _second.Description.Kinds.Add(kind);
        await StartAsync();
        AddShop(isAffected: false);

        var overview = await Host.GetAsync<Overview>("overview");
        Assert.Equal(0, overview.Content.FindingsInUse);
        var (_, body) = await Host.SendAsync($"api/{address}");
        Assert.Contains(problem, body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ABuildSaysWhichSourceDidNotCheckIt(bool isChecked)
    {
        await StartAsync();
        var shop = AddShop(isAffected: false);
        _second.AddBuild(shop, isChecked);

        var overview = (await Host.GetAsync<Overview>("overview")).Content;
        Assert.Equal((0, !isChecked), (overview.FindingsInUse, overview.CanBeMore));
        Assert.Equal(!isChecked, (await Host.GetAsync<FindingList>("vulnerabilities?environment=test")).Content.CanBeMore);
        var build = (await Host.GetAsync<BuildDetail>($"builds/{shop}")).Content;
        Assert.Equal((0, true), (build.OpenFindings, build.IsAnalyzed));
        Assert.Equal(isChecked ? [] : ["Invented scanner"], build.NotCheckedBy);
    }

    [Fact]
    public async Task ASourceWithoutAResultForABuildDidNotCheckIt()
    {
        await StartAsync();
        var shop = AddShop();

        var build = (await Host.GetAsync<BuildDetail>($"builds/{shop}")).Content;
        Assert.Equal((1, true), (build.OpenFindings, build.IsAnalyzed));
        Assert.Equal(["Invented scanner"], build.NotCheckedBy);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NothingIsGoneBecauseASourceDidNotLookAgain(bool isChecked)
    {
        await StartAsync();
        var old = AddShop(isAffected: false);
        var newest = Host.Hub.AddBuild("CONTAINER", "registry.example.com/shop", "2.0", latest: true);
        Host.Hub.Server.Projects[0]["isLatest"] = false;
        Host.Hub.AddComponent(newest, "Quill", "1.0", Quill);
        _second.AddBuild(old);
        _second.AddFinding(old, "CVE-2026-9", "Quill", "1.0", Quill);
        _second.AddBuild(FakeHub.GetId(newest), isChecked);

        var comparison = (await Host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(newest)}")).Content.Comparison!;
        Assert.Equal(isChecked ? ["CVE-2026-9"] : null, comparison.Fixed);
        Assert.Equal(isChecked ? [] : null, comparison.Introduced);
        var finding = (await Host.GetAsync<FindingDetail>($"vulnerability?vulnerability=CVE-2026-9&component={Uri.EscapeDataString(Quill)}")).Content;
        Assert.Equal(isChecked ? false : null, Assert.Single(finding.NewestBuilds).IsAffected);
        Assert.Equal((0, !isChecked), ((await Host.GetAsync<FindingList>("vulnerabilities?use=Newest")).Content is var list ? (list.Total, list.CanBeMore) : default));
        Assert.False((await Host.GetAsync<FindingList>("vulnerabilities?use=InUse")).Content.CanBeMore);
        Assert.False((await Host.GetAsync<FindingList>("vulnerabilities?use=Other")).Content.CanBeMore);
        Assert.False((await Host.GetAsync<FindingList>("vulnerabilities?environment=test")).Content.CanBeMore);
    }

    [Theory]
    [InlineData("prune", false)]
    [InlineData("other", true)]
    public async Task ANewestBuildThatIsNotCheckedAnyMoreCountsUnlessItIsMarkedForPruning(string tag, bool canBeMore)
    {
        await StartAsync(withSecond: false);
        Host.Hub.AddBuild("CONTAINER", "registry.example.com/old", "1.0", latest: true, active: false, tags: tag);

        Assert.Equal(canBeMore, (await Host.GetAsync<FindingList>("vulnerabilities?use=Newest")).Content.CanBeMore);
    }

    [Fact]
    public async Task ABuildThatNoSourceCheckedNamesNone()
    {
        await StartAsync();
        var shop = AddShop(isAffected: false);
        Host.Hub.Server.Projects.Single().Remove("lastVulnerabilityAnalysis");
        _second.AddBuild(shop, isChecked: false);

        var build = (await Host.GetAsync<BuildDetail>($"builds/{shop}")).Content;
        Assert.Equal((null, false, 0), (build.OpenFindings, build.IsAnalyzed, build.NotCheckedBy.Count));
    }

    [Fact]
    public async Task ASearchForAVulnerabilityAsksAllPlugins()
    {
        await StartAsync();
        var shop = AddShop();
        _second.AddBuild(shop);
        _second.Affected = new AffectedBuilds { IsKnown = true, Numbers = { "CVE-2026-9" }, BuildIds = { shop.ToString(), Guid.NewGuid().ToString() } };

        var found = await Host.GetAsync<SearchResult>("search?q=CVE-2026-9");
        Assert.True(found.Content.Vulnerability!.IsKnown);
        Assert.Equal("test", Assert.Single(found.Content.Vulnerability.Usage).Environment);
        Assert.Contains("1 build in this result is missing", Assert.Single(found.Problems), StringComparison.Ordinal);

        _second.FailsAfter = 0;
        var partly = await Host.GetAsync<SearchResult>("search?q=CVE-2026-9");
        Assert.False(partly.Content.Vulnerability!.IsKnown);
        Assert.Contains("One of the sources of vulnerabilities did not answer", Assert.Single(partly.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public async Task APluginCannotPutItsAddressOrTheKeyOnAPage()
    {
        await StartAsync();
        AddShop();
        _second.FailsAfter = 0;
        _second.Failure = new(Grpc.Core.StatusCode.Unavailable, $"Bearer {SourcePlugin.Key}\nat {_second.Address} failed");

        foreach (var address in new[] { "api/overview", "api/plugins", "api/search?q=CVE-2026-1" })
        {
            var (_, body) = await Host.SendAsync(address);

            Assert.Contains("(key)", body, StringComparison.Ordinal);
            Assert.DoesNotContain(new Uri(_second.Address).Authority, body, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(Host.Lines, x => x.Contains(SourcePlugin.Key, StringComparison.Ordinal) || x.Contains(new Uri(_second.Address).Authority, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AContainerThatNeverAnsweredIsSaidWithoutItsAddress()
    {
        await StartAsync(withSecond: false, options: ["--plugins", "http://127.0.0.1:1"]);

        var (status, body) = await Host.SendAsync("api/overview");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Contains("Plugin container 1 cannot be reached.", body, StringComparison.Ordinal);

        var plugin = Assert.Single((await Host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content);
        Assert.Equal((PluginState.Failed, "Plugin container 1", null), (plugin.State, plugin.Name, plugin.AnsweredAt));
        Assert.DoesNotContain(Host.Lines, x => x.Contains("127.0.0.1:1 ", StringComparison.Ordinal) || x.Contains("127.0.0.1:1)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnAnswerThatMakesNoSenseIsAFailure()
    {
        await StartAsync();
        AddShop();
        _second.Parts.Add(new FindingsPart { Finding = new Finding { BuildId = "1", VulnerabilityId = "nowhere", Component = new Component { Name = "log" } } });

        var overview = await Host.GetAsync<Overview>("overview");

        Assert.Equal(1, overview.Content.FindingsInUse);
        Assert.Contains("The answer of Invented scanner could not be used.", Assert.Single(overview.Details), StringComparison.Ordinal);
    }

    private async Task StartAsync(bool withSecond = true, params string[] options)
    {
        await _second.StartAsync();
        _host = await TestHost.StartWithAsync(withSecond ? [_second.Address] : [], options);
    }

    private Guid AddShop(bool isAffected = true)
    {
        var shop = Host.Hub.AddBuild("CONTAINER", "registry.example.com/shop", "1.0", latest: true, tags: "env:test");
        var component = Host.Hub.AddComponent(shop, "Quill", "1.0", Quill);
        if (isAffected)
        {
            Host.Hub.AddFinding(shop, component, "CVE-2026-1");
        }

        return FakeHub.GetId(shop);
    }

    private async Task<PluginStatus> GetSecondAsync() => (await Host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content.Single(x => x.Name == "Invented scanner");
}
