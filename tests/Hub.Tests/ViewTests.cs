using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Decisions;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Hub.Views;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What the host concludes from the data of the hub.</summary>
public sealed class ViewTests : IAsyncLifetime
{
    private const string Api = "registry.example.com/orders/orders-api";
    private const string Newtonsoft = "pkg:nuget/Newtonsoft.Json@12.0.1";

    private TestHost _host = null!;

    private FakeHub Hub => _host.Hub;

    public async ValueTask InitializeAsync() => _host = await TestHost.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task AFindingReachesTheEnvironmentsThroughTheContainers()
    {
        // The application has no tag of its own yet, because Dependency-Track was not told since its upload
        Hub.AddBuild("CONTAINER", Api, "4.2.96", tags: ["env:cluster-1/customer-a/production", "env:cluster-1", "line:4.2", "reviewed"]);
        var orders = Hub.AddBuild("APPLICATION", "Orders", "4.2.96");
        Hub.Server.AddBundle("Suite", "2026.1", (Api, "4.2.96", [("Orders", "4.2.96")]));
        Find(orders);

        var finding = (await _host.GetAsync<FindingDetail>(Address("CVE-2026-1", Newtonsoft))).Content;

        Assert.Equal(["cluster-1", "cluster-1/customer-a/production"], finding.Usage.Select(x => x.Environment));
        Assert.All(finding.Usage, x => Assert.Equal("orders-api", Assert.Single(x.Containers).ShortName));
        Assert.All(finding.Usage, x => Assert.Equal("Orders", Assert.Single(x.Applications).Name));
        Assert.Equal("Suite", Assert.Single(finding.Bundles).Name);
        Assert.Equal(FindingUse.InUse, finding.Summary.Use);
        Assert.Equal(2, finding.Summary.Environments);
    }

    [Theory]
    [InlineData("alpine-baselayout")]
    [InlineData("debian-archive-keyring")]
    [InlineData("ubuntu-pro-client")]
    [InlineData("go-sqlite3")]
    [InlineData("osv-scanner")]
    [InlineData("cve-bin-tool")]
    [InlineData("snyk-docker-plugin")]
    [InlineData("ghsa-tool")]
    public async Task APackageWithTheNameOfADistributionIsNoNumber(string name)
    {
        Hub.AddComponent(Hub.AddBuild("CONTAINER", "small", "1"), name, "1.0", $"pkg:deb/ubuntu/{name}@1.0");

        var search = (await _host.GetAsync<SearchResult>($"search?q={name}")).Content;

        Assert.Null(search.Vulnerability);
        Assert.Equal(name, Assert.Single(search.Components).Name);
    }

    [Theory]
    [InlineData("GO-2024-2687")]
    [InlineData("go-2024-2687")]
    [InlineData("CVE-2026-1")]
    [InlineData("OSV-2020-111")]
    [InlineData("GHSA-aaaa-bbbb-cccc")]
    [InlineData("SNYK-JS-EXAMPLE-567746")]
    [InlineData("sonatype-2020-1234")]
    [InlineData("MAL-2024-1234")]
    [InlineData("PYSEC-2021-12")]
    [InlineData("RUSTSEC-2021-0001")]
    [InlineData("JVNDB-2021-001234")]
    [InlineData("VULNDB-12345")]
    [InlineData("USN-5432-1")]
    [InlineData("DSA-5432-1")]
    [InlineData("DLA-3432-1")]
    [InlineData("UBUNTU-CVE-2026-5")]
    public async Task ANumberIsSearchedAsANumber(string number)
    {
        var search = (await _host.GetAsync<SearchResult>($"search?q={number}")).Content;

        Assert.NotNull(search.Vulnerability);
    }

    [Fact]
    public async Task ALinkWithANumberOfTwoProblemsOpensNone()
    {
        var build = Hub.AddBuild("APPLICATION", "Orders", "1");
        var component = Hub.AddComponent(build, "Quill", "1.0", "pkg:nuget/Quill@1.0");
        foreach (var number in new[] { "CVE-2026-1", "CVE-2026-2" })
        {
            Hub.AddFinding(build, component, number, alias: new JsonObject { ["cveId"] = number, ["ghsaId"] = "GHSA-aaaa-bbbb-cccc" });
        }

        using var response = await _host.Client.GetAsync(new Uri($"api/{Address("GHSA-aaaa-bbbb-cccc", "pkg:nuget/Quill@1.0")}", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>Dependency-Track has no link between the two numbers.</summary>
    [Fact]
    public async Task AVulnerabilityOfADistributionHasItsCveNumber()
    {
        const string Purl = "pkg:deb/ubuntu/quill@2.0?arch=source";
        var server = Hub.AddBuild("DEVICE", "web-01", "1");
        var component = Hub.AddComponent(server, "quill", "2.0", Purl);
        Hub.AddFinding(server, component, "UBUNTU-CVE-2026-5", source: "OSV");
        Hub.AddFinding(server, component, "CVE-2026-5", isExploited: true);
        // Only the distribution reports this one
        Hub.AddFinding(server, Hub.AddComponent(server, "ink", "1.0", "pkg:deb/ubuntu/ink@1.0?arch=source"), "UBUNTU-CVE-2026-6", source: "OSV");
        Hub.Attacked["CVE-2026-6"] = true;
        Hub.Likelihoods["CVE-2026-6"] = 0.9;
        Hub.Vulnerabilities["OSV/UBUNTU-CVE-2026-5"] = ([], [server]);

        // Both are one problem, also under a link from before
        var rows = (await _host.GetAsync<FindingList>("vulnerabilities?take=100")).Content.Items.OrderBy(x => x.Vulnerability, StringComparer.Ordinal).ToList();
        Assert.Equal([("CVE-2026-5", true), ("CVE-2026-6", true)], rows.Select(x => (x.Vulnerability, x.IsExploited)));
        Assert.Equal(0.9, rows[1].Likelihood);
        var row = rows[0];
        foreach (var number in new[] { "CVE-2026-5", "UBUNTU-CVE-2026-5" })
        {
            var finding = (await _host.GetAsync<FindingDetail>(Address(number, row.Component))).Content;
            Assert.Equal(("CVE-2026-5", 2), (finding.Summary.Vulnerability, finding.Sources.Count));
            Assert.Equal(["UBUNTU-CVE-2026-5"], finding.OtherNames);

            var search = (await _host.GetAsync<SearchResult>($"search?q={number}")).Content;
            Assert.True(search.Vulnerability?.IsKnown);
        }
    }

    [Theory]
    [InlineData(4, 2, true)]
    [InlineData(4, 0, true)]
    [InlineData(5, 3, false)]
    [InlineData(2, 4, false)]
    public async Task ABuildWithHalfTheComponentsOfTheOneBeforeGetsAWarning(int before, int after, bool isShorter)
    {
        // The one before is the last one uploaded, whatever the version says, and nobody needs to use it
        AddBuild("9.0", 1, 6);
        var old = AddBuild("1.0", 2, before, isActive: false);
        var current = AddBuild("1.1", 3, after);
        AddBuild("1.2", 4, 9);

        var build = (await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(current)}")).Content;

        Assert.Equal(isShorter ? (FakeHub.GetId(old), before, after) : ((Guid, int, int)?)null, build.Shorter is { } x ? (x.Before.Id!.Value, x.ComponentsBefore, x.Components) : null);
        Assert.Null((await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(Hub.Server.Projects[0])}")).Content.Shorter);
    }

    [Fact]
    public async Task ACorrectionIsComparedWithItsOwnVersionLine()
    {
        AddBuild("1.0", 1, 4, tags: "line:1");
        AddBuild("2.0", 2, 40, tags: "line:2");
        var correction = AddBuild("1.1", 3, 4, tags: "LINE:1");
        var third = AddBuild("3.0", 4, 2, tags: "line:3");

        Assert.Null((await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(correction)}")).Content.Shorter);
        // The first one of a line has only the others, and 1.1 is much shorter than 2.0
        Assert.Equal("2.0", (await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(third)}")).Content.Shorter!.Before.Version);
    }

    [Fact]
    public async Task TheWarningStaysWhileTheSbomsAreShort()
    {
        AddBuild("1.0", 1, 8);
        // What creates it is broken from here
        List<JsonObject> builds = [.. Enumerable.Range(2, 6).Select(x => AddBuild($"1.{x}", x, 1))];
        var empty = Hub.AddBuild("CONTAINER", "Orders", "1.8");

        List<string?> found = [];
        foreach (var build in builds)
        {
            found.Add((await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(build)}")).Content.Shorter?.Before.Version);
        }

        // Only the last five are read, so it can also be on purpose
        Assert.Equal(["1.0", "1.0", "1.0", "1.0", "1.0", null], found);
        Assert.Null((await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(empty)}")).Content.Shorter);
    }

    [Fact]
    public async Task TwoEmptyBuildsAreNotShorterThanEachOther()
    {
        AddBuild("1.0", 1, 0);
        var current = AddBuild("1.1", 2, 0);

        Assert.Null((await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(current)}")).Content.Shorter);
    }

    [Fact]
    public async Task FilesAndRepeatedComponentsAreNotCounted()
    {
        AddBuild("1.0", 1, 4);
        var current = AddBuild("1.1", 2, 2);
        Hub.AddComponent(current, "Part0", "1.0", "pkg:nuget/Part0@1.0");
        Hub.AddComponent(current, "orders.dll", "", null)["classifier"] = "FILE";

        var shorter = (await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(current)}")).Content.Shorter;

        Assert.Equal((4, 2), (shorter?.ComponentsBefore, shorter?.Components));
    }

    [Fact]
    public async Task ABuildIsShownWhenTheOneInUseCannotBeRead()
    {
        var used = AddBuild("1.0", 1, 4, tags: "env:test");
        var current = AddBuild("1.1", 2, 4);
        Hub.Override = x => x.RequestUri!.AbsolutePath.Contains(FakeHub.GetId(used).ToString(), StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.Forbidden) : null;

        var answer = await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(current)}");

        Assert.Equal((4, null), (answer.Content.Components.Count, answer.Content.Comparison));
        Assert.Contains(answer.Problems, x => x.Contains("The build that most environments use, 1.0, could not be read", StringComparison.Ordinal));

        Hub.Override = _ => null;
        Assert.NotNull((await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(current)}")).Content.Comparison);
    }

    [Fact]
    public async Task ABuildDoesNotWaitLongForTheOneInUse()
    {
        // The older one, so nothing changed since then
        var current = AddBuild("1.0", 1, 4);
        var used = AddBuild("1.1", 2, 4, tags: "env:test");
        var answered = new TaskCompletionSource();
        Hub.Slow = ($"/v1/component/project/{FakeHub.GetId(used)}", answered.Task);
        _host.Time.Wait = TimeSpan.FromMilliseconds(50);
        var address = $"builds/{FakeHub.GetId(current)}";

        var answer = await _host.GetAsync<BuildDetail>(address);

        Assert.Equal((4, null), (answer.Content.Components.Count, answer.Content.Comparison));
        Assert.Contains("The build that most environments use, 1.1, is still being read, so the differences to it are not shown. Open this page again in a moment.", answer.Problems);

        _host.Time.Wait = null;
        answered.SetResult();
        Assert.NotNull((await _host.GetAsync<BuildDetail>(address)).Content.Comparison);
        Assert.Single(Hub.Paths, x => x.StartsWith($"/v1/component/project/{FakeHub.GetId(used)}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheWarningAboutAShortSbomDoesNotWaitLong()
    {
        var old = AddBuild("1.0", 1, 8);
        var current = AddBuild("1.1", 2, 1);
        var answered = new TaskCompletionSource();
        Hub.Slow = ($"/v1/component/project/{FakeHub.GetId(old)}", answered.Task);
        _host.Time.Wait = TimeSpan.FromMilliseconds(50);
        var address = $"builds/{FakeHub.GetId(current)}";

        var answer = await _host.GetAsync<BuildDetail>(address);

        Assert.Null(answer.Content.Shorter);
        Assert.Contains("An earlier build, 1.0, is still being read, so nobody knows whether this SBOM is much shorter. Open this page again in a moment.", answer.Problems);

        _host.Time.Wait = null;
        answered.SetResult();
        Assert.NotNull((await _host.GetAsync<BuildDetail>(address)).Content.Shorter);
    }

    [Fact]
    public async Task ABuildIsShownWhenTheOneBeforeCannotBeRead()
    {
        var old = AddBuild("1.0", 1, 4);
        var current = AddBuild("1.1", 2, 1);
        Hub.Override = x => x.RequestUri!.AbsolutePath.Contains(FakeHub.GetId(old).ToString(), StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.Forbidden) : null;

        var answer = await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(current)}");

        Assert.Null(answer.Content.Shorter);
        Assert.Contains(answer.Problems, x => x.Contains("An earlier build, 1.0, could not be read", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("PLATFORM", 2)]
    [InlineData("APPLICATION", 1)]
    public async Task OnlyClustersAreToldApartByTheCaseOfTheirName(string classifier, int expected)
    {
        foreach (var (name, version) in new[] { ("East", "1.33.4"), ("east", "1.31.0") })
        {
            var build = Hub.AddBuild(classifier, name, version, latest: true, tags: $"env:{version}");
            Hub.AddFinding(build, Hub.AddComponent(build, "Quill", "1.0", "pkg:nuget/Quill@1.0"), "CVE-2026-1");
            if (classifier == "PLATFORM")
            {
                build["purl"] = $"pkg:k8s/k8s.io%2Fkubernetes@{version}";
            }
        }

        var products = (await _host.GetAsync<ProductList>("products")).Content;
        Assert.Equal(expected, (classifier == "PLATFORM" ? products.Clusters : products.Applications).Count);
        var finding = (await _host.GetAsync<FindingDetail>("vulnerability?vulnerability=CVE-2026-1&component=pkg%3Anuget%2FQuill%401.0")).Content;
        Assert.Equal((expected, expected), (finding.NewestBuilds.Count, finding.Summary.Products.Count));
        if (expected == 2)
        {
            Assert.Equal(["1.31.0", "1.33.4"], finding.NewestBuilds.Select(x => x.Build!.Version).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public async Task AVmIsNoApplicationWithTheSameName()
    {
        foreach (var (classifier, version) in new[] { ("APPLICATION", "1"), ("DEVICE", "(vm)") })
        {
            var build = Hub.AddBuild(classifier, "web-01", version, tags: classifier == "DEVICE" ? [] : ["env:east"]);
            Hub.AddFinding(build, Hub.AddComponent(build, "Quill", "1.0", "pkg:nuget/Quill@1.0"), "CVE-2026-1");
        }

        var products = (await _host.GetAsync<ProductList>("products")).Content;
        Assert.Equal((1, 1), (products.Applications.Count, products.Vms.Count));
        var finding = (await _host.GetAsync<FindingDetail>("vulnerability?vulnerability=CVE-2026-1&component=pkg%3Anuget%2FQuill%401.0")).Content;
        Assert.Equal(2, finding.Summary.Products.Count);
        Assert.Equal([(BuildKind.Application, "1"), (BuildKind.Vm, "")], finding.Builds.Select(x => (x.Build.Kind, x.Build.Version)).Order());
    }

    [Fact]
    public async Task TheOneSbomOfAVmIsItsNewestBuild()
    {
        var application = Hub.AddBuild("APPLICATION", "Orders", "1", latest: true);
        var vm = Hub.AddBuild("DEVICE", "web-01", "(vm)");
        var before = Hub.AddBuild("DEVICE", "web-01", "22.04");
        foreach (var build in new[] { application, before, vm })
        {
            Hub.AddFinding(build, Hub.AddComponent(build, "Quill", "1.0", "pkg:nuget/Quill@1.0"), "CVE-2026-1");
        }

        var finding = (await _host.GetAsync<FindingDetail>("vulnerability?vulnerability=CVE-2026-1&component=pkg%3Anuget%2FQuill%401.0")).Content;
        Assert.Equal((NewestState.Affected, FindingUse.InUse), (finding.Summary.Newest, finding.Summary.Use));
        // Its name opens this one
        Assert.Equal(FakeHub.GetId(vm), Assert.Single(finding.Summary.Products, x => x.Name == "web-01").Build);
        Assert.Equal([FakeHub.GetId(application), FakeHub.GetId(vm)], finding.NewestBuilds.Select(x => x.Build!.Id!.Value));
        Assert.Equal(1, Assert.Single((await _host.GetAsync<ProductList>("products")).Content.Vms).FindingsInNewest);
        Assert.True((await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(vm)}")).Content.IsLatest);
        Assert.False((await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(before)}")).Content.IsLatest);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AVmThatWasNeverCheckedIsNotSilent(bool isChecked)
    {
        var vm = Hub.AddBuild("DEVICE", "web-01", "(vm)");
        if (!isChecked)
        {
            vm.Remove("lastVulnerabilityAnalysis");
        }

        // Without the counts, the page says that nothing is known
        Assert.Equal(isChecked, (await _host.GetAsync<FindingList>("vulnerabilities")).Content.Counts != null);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ADecisionAboutAClusterIsOnlyForItsExactName(bool isCluster, bool expected)
    {
        var project = new HubProject { Uuid = Guid.NewGuid(), Name = "east", IsContainer = false, IsCluster = isCluster, IsLatest = true, IsActive = true, Tags = [] };
        var finding = new Finding { Project = project.Uuid, Component = new() { Name = "quill", Version = "1.0" }, Vulnerability = new() { Id = "CVE-2026-1", Name = "CVE-2026-1", Names = ["CVE-2026-1"], Source = "NVD" } };
        var decision = new Decision { Id = Guid.NewGuid(), Vulnerability = "CVE-2026-1", Component = finding.Component.Key, Kind = DecisionKind.NotAffected, Scope = DecisionScope.Product, Product = "East", IsCluster = isCluster, Reason = "x", MadeBy = "x", MadeAt = default };

        Assert.Equal((expected, true), (DecisionRules.Covers(decision, project, finding, new HashSet<string>()), DecisionRules.Covers(decision, project with { Name = "East" }, finding, new HashSet<string>())));
    }

    [Fact]
    public async Task TwoRecordsOfOneProblemAreOneFinding()
    {
        var orders = Hub.AddBuild("APPLICATION", "Orders", "4.2.96", tags: "env:test");
        var component = Hub.AddComponent(orders, "Newtonsoft.Json", "12.0.1", Newtonsoft);
        var alias = new JsonObject { ["cveId"] = "CVE-2026-1", ["ghsaId"] = "GHSA-aaaa-bbbb-cccc" };
        Hub.AddFinding(orders, component, "CVE-2026-1", "MEDIUM", 5.4, alias: alias.DeepClone().AsObject());
        Hub.AddFinding(orders, component, "GHSA-aaaa-bbbb-cccc", "HIGH", 7.5, "GITHUB", alias: alias);

        var overview = (await _host.GetAsync<Overview>("overview")).Content;
        Assert.Equal(1, overview.FindingsInUse);

        var finding = (await _host.GetAsync<FindingDetail>(Address(overview.Top[0].Vulnerability, overview.Top[0].Component))).Content;
        Assert.Equal("CVE-2026-1", finding.Summary.Vulnerability);
        Assert.Equal(["GHSA-aaaa-bbbb-cccc"], finding.OtherNames);
        // The worst one counts
        Assert.Equal(new Rating(Severity.High, 7.5), finding.Summary.Rating);
        Assert.Equal(["GITHUB", "NVD"], finding.Sources.Select(x => x.Source).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task WhatAttackersUseComesFirst()
    {
        var orders = Hub.AddBuild("APPLICATION", "Orders", "1.0", tags: ["env:test", "env:production"]);
        var shop = Hub.AddBuild("APPLICATION", "Shop", "1.0", tags: "env:test");
        void Add(JsonObject build, string number, string severity, bool isExploited, double? likelihood) =>
            Hub.AddFinding(build, Hub.AddComponent(build, "Newtonsoft.Json", "12.0.1", Newtonsoft), number, severity, 5, isExploited: isExploited, likelihood: likelihood);
        Add(orders, "CVE-2026-1", "CRITICAL", false, null);
        Add(orders, "CVE-2026-2", "HIGH", false, 0.009);
        Add(orders, "CVE-2026-3", "MEDIUM", false, 0.09);
        Add(shop, "CVE-2026-4", "HIGH", false, 0.01);
        Add(shop, "CVE-2026-5", "LOW", false, 0.1);
        Add(shop, "CVE-2026-6", "LOW", true, null);

        var all = (await _host.GetAsync<FindingList>("vulnerabilities")).Content;
        Assert.Equal(["CVE-2026-6", "CVE-2026-4", "CVE-2026-5", "CVE-2026-1", "CVE-2026-2", "CVE-2026-3"], all.Items.Select(x => x.Vulnerability));
        Assert.Equal((true, true, null), (all.Items[0].IsExploited, all.Items[0].IsUrgent, all.Items[0].Likelihood));
        // The first one could be urgent too
        Assert.Equal((3, 1), (all.Urgent, all.WithoutLikelihood));

        var urgent = (await _host.GetAsync<FindingList>("vulnerabilities?urgent=true&severity=Low")).Content;
        Assert.Equal(["CVE-2026-6", "CVE-2026-5"], urgent.Items.Select(x => x.Vulnerability));
        // The severities count only the urgent ones, and the number of the urgent ones only this severity
        Assert.Equal((1, 2, 2), (urgent.Severities[Severity.High], urgent.Severities[Severity.Low], urgent.Urgent));
    }

    [Fact]
    public async Task OneRecordOfAProblemIsEnoughToSayThatAttackersUseIt()
    {
        var orders = Hub.AddBuild("APPLICATION", "Orders", "1.0", tags: "env:test");
        var component = Hub.AddComponent(orders, "Newtonsoft.Json", "12.0.1", Newtonsoft);
        var alias = new JsonObject { ["cveId"] = "CVE-2026-1", ["ghsaId"] = "GHSA-aaaa-bbbb-cccc" };
        Hub.AddFinding(orders, component, "CVE-2026-1", "MEDIUM", alias: alias.DeepClone().AsObject(), isExploited: true, likelihood: 0.4);
        Hub.AddFinding(orders, component, "GHSA-aaaa-bbbb-cccc", "HIGH", source: "GITHUB", alias: alias);

        var finding = Assert.Single((await _host.GetAsync<FindingList>("vulnerabilities")).Content.Items);

        Assert.Equal((true, 0.4), (finding.IsExploited, finding.Likelihood));
    }

    [Fact]
    public async Task TheFindingsAreSortedByUse()
    {
        Find(Hub.AddBuild("APPLICATION", "Orders", "1.0", tags: "env:test"), "CVE-2026-1");
        Find(Hub.AddBuild("APPLICATION", "Orders", "2.0", latest: true), "CVE-2026-2");
        Find(Hub.AddBuild("APPLICATION", "Orders", "1.5"), "CVE-2026-3", "LOW", 2);

        var all = (await _host.GetAsync<FindingList>("vulnerabilities")).Content;
        Assert.Equal([1, 1, 1], [all.Counts![FindingUse.InUse], all.Counts[FindingUse.Newest], all.Counts[FindingUse.Other]]);

        Assert.Equal("CVE-2026-1", Assert.Single((await _host.GetAsync<FindingList>("vulnerabilities?use=InUse")).Content.Items).Vulnerability);
        Assert.Equal("CVE-2026-2", Assert.Single((await _host.GetAsync<FindingList>("vulnerabilities?use=Newest")).Content.Items).Vulnerability);
        Assert.Empty((await _host.GetAsync<FindingList>("vulnerabilities?use=Other&severity=Critical")).Content.Items);
        // The severity does not change its own numbers, so the reader sees what the other choices have
        var low = (await _host.GetAsync<FindingList>("vulnerabilities?severity=Low")).Content;
        Assert.Equal("CVE-2026-3", Assert.Single(low.Items).Vulnerability);
        Assert.Equal((0, 1), (low.Counts![FindingUse.InUse], low.Counts[FindingUse.Other]));
        Assert.Equal((1, 3), (low.Severities[Severity.Low], low.Severities.Values.Sum()));
        Assert.Equal(3, (await _host.GetAsync<FindingList>("vulnerabilities?severity=Low&severity=High")).Content.Total);
        Assert.Single((await _host.GetAsync<FindingList>("vulnerabilities?environment=TEST")).Content.Items);
        Assert.Empty((await _host.GetAsync<FindingList>("vulnerabilities?environment=other")).Content.Items);

        var cut = (await _host.GetAsync<FindingList>("vulnerabilities?take=2")).Content;
        Assert.Equal((2, 3), (cut.Items.Count, cut.Total));
    }

    [Fact]
    public async Task TheNewestBuildIsComparedByVulnerability()
    {
        // The newest one has a later version of the component with the same problem
        Find(Hub.AddBuild("APPLICATION", "Billing", "1.0", tags: "env:test"), "CVE-2026-1");
        var billing = Hub.AddBuild("APPLICATION", "Billing", "2.0", latest: true);
        Hub.AddFinding(billing, Hub.AddComponent(billing, "Newtonsoft.Json", "12.0.2", "pkg:nuget/Newtonsoft.Json@12.0.2"), "CVE-2026-1");
        Find(Hub.AddBuild("APPLICATION", "Orders", "1.0", tags: "env:test"), "CVE-2026-1");
        Hub.AddBuild("APPLICATION", "Orders", "2.0", latest: true);
        Find(Hub.AddBuild("APPLICATION", "Portal", "1.0", tags: "env:test"), "CVE-2026-1");

        var finding = (await _host.GetAsync<FindingDetail>(Address("CVE-2026-1", Newtonsoft))).Content;

        Assert.Equal([("Billing", true), ("Orders", false), ("Portal", (bool?)null)], finding.NewestBuilds.Select(x => (x.Name, x.IsAffected)));
        Assert.Equal(NewestState.Unknown, finding.Summary.Newest);
    }

    [Fact]
    public async Task ABuildThatOnlyABundleKnowsIsMissing()
    {
        Hub.AddBuild("CONTAINER", Api, "1.0", tags: "env:test");
        // A failed upload leaves an entry without an SBOM
        var empty = Hub.Server.Add("Billing", "1.0");
        empty["classifier"] = null;
        Hub.Server.AddBundle("Suite", "1.0", (Api, "1.0", [("Orders", "1.0"), ("Billing", "1.0")]), ("registry.example.com/portal", "1.0", []));
        Hub.Server.AddBundle("Suite", "0.9", ("registry.example.com/old", "0.9", []))["active"] = false;

        var overview = (await _host.GetAsync<Overview>("overview")).Content;

        Assert.Equal(["Billing", "Orders", "registry.example.com/portal"], overview.Missing.Select(x => x.Build.Name));
        Assert.All(overview.Missing, x => Assert.Null(x.Build.Id));
        Assert.Equal(["test"], overview.Missing[0].Environments);
        Assert.Empty(overview.Missing[2].Environments);
        Assert.Equal(["Billing:1.0"], overview.EmptyEntries);
        Assert.Equal(2, Assert.Single((await _host.GetAsync<IReadOnlyList<EnvironmentSummary>>("environments")).Content).Missing);
    }

    [Fact]
    public async Task ALongListOfMissingBuildsIsCutButCounted()
    {
        Hub.Server.AddBundle("Suite", "1.0", (Api, "1.0", [.. Enumerable.Range(0, 150).Select(x => ($"App-{x}", "1.0"))]));

        var overview = (await _host.GetAsync<Overview>("overview")).Content;

        Assert.Equal((151, OverviewView.MaximumMissing), (overview.MissingTotal, overview.Missing.Count));
    }

    [Fact]
    public async Task ABundleRunsWhereAllItsContainersDoAlsoThoseWithoutAnSbom()
    {
        Hub.AddBuild("CONTAINER", Api, "1.0", tags: ["env:one", "env:two"]);
        Hub.AddBuild("CONTAINER", "registry.example.com/portal", "1.0", tags: "env:one");
        Hub.Server.AddBundle("Complete", "1.0", (Api, "1.0", []), ("registry.example.com/portal", "1.0", []));
        Hub.Server.AddBundle("Unknown", "1.0", (Api, "1.0", []), ("registry.example.com/missing", "1.0", []));

        var bundles = (await _host.GetAsync<ProductList>("products")).Content.Bundles;

        Assert.Equal([("Complete", 1), ("Unknown", 0)], bundles.Select(x => (x.Build.Name, x.Environments)));
    }

    [Fact]
    public async Task AClusterIsNeitherABundleNorAnApplication()
    {
        const string Kubernetes = "pkg:github/kubernetes/kubernetes@v1.33.4";
        var cluster = Hub.AddBuild("PLATFORM", "cluster-a", "1.33.4", latest: true, tags: ["env:cluster-a", "env:test"]);
        cluster["purl"] = "pkg:k8s/k8s.io%2Fkubernetes@v1.33.4";
        Hub.AddFinding(cluster, Hub.AddComponent(cluster, "kubernetes", "1.33.4", Kubernetes), "CVE-2026-1");
        Hub.AddComponent(cluster, "kubelet", "1.33.4", "pkg:k8s/k8s.io%2Fkubelet@v1.33.4");
        Hub.AddComponent(cluster, "kube-dns", null, "pkg:k8s/kube-dns");
        Hub.Server.AddBundle("Suite", "1.0", (Api, "1.0", []));

        var products = (await _host.GetAsync<ProductList>("products")).Content;
        Assert.Equal(("cluster-a", 2, 1), Assert.Single(products.Clusters.Select(x => (x.Name, x.Environments, x.FindingsInUse))));
        Assert.Empty(products.Applications);
        Assert.Equal("Suite", Assert.Single(products.Bundles).Build.Name);

        var environment = (await _host.GetAsync<EnvironmentDetail>("environment?name=test")).Content;
        Assert.Equal((1, BuildKind.Cluster), (environment.Findings, Assert.Single(environment.Clusters).Build.Kind));

        var finding = (await _host.GetAsync<FindingDetail>(Address("CVE-2026-1", Kubernetes))).Content;
        Assert.Equal("cluster-a", Assert.Single(finding.Clusters).Name);
        Assert.Empty(finding.Applications);
        Assert.Equal(["cluster-a"], finding.Summary.Products.Select(x => x.Name));
        Assert.All(finding.Usage, x => Assert.Equal(BuildKind.Cluster, Assert.Single(x.Applications).Kind));
        Assert.Equal(BuildKind.Cluster, Assert.Single(finding.NewestBuilds).Kind);

        Assert.Equal(
            [("kubernetes", CheckResult.Found), ("kube-dns", CheckResult.NotChecked), ("kubelet", CheckResult.Clean)],
            (await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(cluster)}")).Content.Components.Select(x => (x.Name, x.Result)));
    }

    [Fact]
    public async Task EveryComponentHasAResult()
    {
        var orders = Hub.AddBuild("APPLICATION", "Orders", "1.0", tags: "env:test");
        Hub.AddFinding(orders, Hub.AddComponent(orders, "Affected", "1.0", "pkg:nuget/Affected@1.0"), "CVE-2026-1");
        Hub.AddComponent(orders, "Clean", "1.0", "pkg:nuget/Clean@1.0");
        Hub.AddComponent(orders, "Nameless", null, null);
        Hub.AddComponent(orders, "Generic", "1.0", "pkg:generic/Generic@1.0");
        Hub.AddViolation(orders, Hub.AddComponent(orders, "Reported", "1.0", "pkg:nuget/Reported@1.0"), "Not checked: something new");
        Hub.AddViolation(orders, Hub.AddComponent(orders, "License", "1.0", "pkg:nuget/License@1.0"), "Forbidden license");

        var build = (await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(orders)}")).Content;

        Assert.Equal(
            [("Affected", CheckResult.Found), ("Nameless", CheckResult.NotIdentified), ("Generic", CheckResult.NotChecked), ("Reported", CheckResult.NotChecked), ("Clean", CheckResult.Clean), ("License", CheckResult.Clean)],
            build.Components.Select(x => (x.Name, x.Result)));
        Assert.Equal(1, (await _host.GetAsync<Overview>("overview")).Content.NotCheckedComponents);
    }

    [Fact]
    public async Task TheNameOfAProductOpensTheBuildInTheMostEnvironments()
    {
        var old = Hub.AddBuild("APPLICATION", "Orders", "1.0", tags: ["env:cluster-1", "env:cluster-2"]);
        var newer = Hub.AddBuild("APPLICATION", "Orders", "2.0", tags: "env:cluster-3");
        var newest = Hub.AddBuild("APPLICATION", "Orders", "3.0", latest: true);
        foreach (var build in new[] { newer, old, newest })
        {
            Hub.AddFinding(build, Hub.AddComponent(build, "Quill", "1.0", "pkg:nuget/Quill@1.0"), "CVE-2026-1");
        }

        var finding = Assert.Single((await _host.GetAsync<FindingList>("vulnerabilities?use=InUse")).Content.Items);

        Assert.Equal(new ProductLink("Orders", FakeHub.GetId(old), "1.0"), Assert.Single(finding.Products));
    }

    [Fact]
    public async Task WhatNoPublicSourceCanKnowIsShownAndNotCountedAsMissing()
    {
        var orders = Hub.AddBuild("APPLICATION", "Orders", "1.0", tags: "env:test");
        var own = Hub.AddComponent(orders, "Orders.Core", "1.0", null);
        var both = Hub.AddComponent(orders, "Both", "1.0", null);
        Hub.AddViolation(orders, own, "No public source: invented");
        Hub.AddViolation(orders, both, "No public source: invented");
        Hub.AddViolation(orders, both, "Not checked: invented");
        Hub.AddViolation(orders, Hub.AddComponent(orders, "Nameless", "1.0", null), "Not checked: invented");

        var build = (await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(orders)}")).Content;

        Assert.Equal(
            [("Both", CheckResult.NotIdentified), ("Nameless", CheckResult.NotIdentified), ("Orders.Core", CheckResult.NoPublicSource)],
            build.Components.Select(x => (x.Name, x.Result)));
        var overview = (await _host.GetAsync<Overview>("overview")).Content;
        Assert.Equal((0, 2), (overview.NotCheckedComponents, overview.NotIdentifiedComponents));
    }

    [Fact]
    public async Task WithoutAnSbomOfWhatIsInUseNoNumberIsZero()
    {
        Hub.AddBuild("CONTAINER", "registry.example.com/dark", "1.0", tags: "env:test").Remove("lastBomImport");

        var overview = (await _host.GetAsync<Overview>("overview")).Content;

        Assert.Equal((0, null, null), (overview.BuildsInUse, overview.NotCheckedComponents, overview.NotIdentifiedComponents));
        var environment = (await _host.GetAsync<EnvironmentDetail>("environment?name=test")).Content;
        Assert.Equal((1, null, null), (environment.Missing.Count, environment.NotCheckedComponents, environment.NotIdentifiedComponents));
        Assert.Null(Assert.Single((await _host.GetAsync<IReadOnlyList<EnvironmentSummary>>("environments")).Content).UncheckedComponents);
    }

    [Fact]
    public async Task ABuildThatWasNeverAnalyzedIsNotClean()
    {
        var orders = Hub.AddBuild("APPLICATION", "Orders", "1.0");
        orders.Remove("lastVulnerabilityAnalysis");
        Hub.AddComponent(orders, "Quill", "1.0", "pkg:nuget/Quill@1.0");

        var build = (await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(orders)}")).Content;

        Assert.Null(build.AnalyzedAt);
        Assert.Equal(CheckResult.NotChecked, build.Components.Single().Result);
    }

    [Fact]
    public async Task AnObsoleteBuildHasNoKnownFindings()
    {
        var orders = Hub.AddBuild("APPLICATION", "Orders", "1.0", active: false, tags: "env:test");
        Hub.AddComponent(orders, "Quill", "1.0", "pkg:nuget/Quill@1.0");

        Assert.Equal(CheckResult.Unknown, (await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(orders)}")).Content.Components.Single().Result);
        Assert.Null((await _host.GetAsync<EnvironmentDetail>("environment?name=test")).Content.Findings);
    }

    [Fact]
    public async Task ABuildIsComparedWithTheOneInMostEnvironments()
    {
        var old = Hub.AddBuild("APPLICATION", "Orders", "1.0", tags: ["env:one", "env:two"]);
        Find(old);
        Hub.AddComponent(old, "Same", "1.0", "pkg:nuget/Same@1.0");
        Hub.AddComponent(old, "Gone", "1.0", "pkg:nuget/Gone@1.0");
        Hub.AddBuild("APPLICATION", "Orders", "1.5", tags: "env:three");
        var newest = Hub.AddBuild("APPLICATION", "Orders", "2.0", latest: true);
        Hub.AddComponent(newest, "Same", "1.0", "pkg:nuget/Same@1.0");
        Hub.AddFinding(newest, Hub.AddComponent(newest, "Newtonsoft.Json", "13.0.3", "pkg:nuget/Newtonsoft.Json@13.0.3"), "CVE-2026-9");

        var comparison = (await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(newest)}")).Content.Comparison!;

        Assert.Equal("1.0", comparison.With.Version);
        Assert.Equal(["Gone", "Newtonsoft.Json"], comparison.Changes.Select(x => x.Name));
        Assert.Empty(comparison.Changes[0].After);
        Assert.Equal(["CVE-2026-1"], comparison.Fixed);
        Assert.Equal(["CVE-2026-9"], comparison.Introduced);
        Assert.Null((await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(old)}")).Content.Comparison);
    }

    [Fact]
    public async Task AComponentIsFoundWithItsEnvironments()
    {
        Find(Hub.AddBuild("APPLICATION", "Orders", "1.0", tags: "env:test"));
        var newest = Hub.AddBuild("APPLICATION", "Orders", "2.0", latest: true);
        Hub.AddComponent(newest, "Newtonsoft.Json", "13.0.3", "pkg:nuget/Newtonsoft.Json@13.0.3");

        var result = (await _host.GetAsync<SearchResult>("search?q=newtonsoft")).Content;

        var hit = Assert.Single(result.Components);
        Assert.Equal(("Newtonsoft.Json", "nuget"), (hit.Name, hit.Type));
        Assert.Equal(["12.0.1", "13.0.3"], hit.Versions.Select(x => x.Version));
        Assert.Equal(["CVE-2026-1"], hit.Versions[0].Vulnerabilities);
        Assert.Equal("test", Assert.Single(hit.Versions[0].Usage).Environment);
        Assert.Empty(hit.Versions[1].Vulnerabilities!);
        Assert.Empty(hit.Versions[1].Usage);
        Assert.Equal("2.0", Assert.Single(hit.Versions[1].Unused).Version);
    }

    [Fact]
    public async Task WhatABundleListsIsFoundAsABuild()
    {
        Hub.AddBuild("CONTAINER", Api, "1.0", tags: "env:test");
        Hub.Server.AddBundle("Suite", "1.0", (Api, "1.0", []));

        var result = (await _host.GetAsync<SearchResult>("search?q=orders-api")).Content;

        Assert.Empty(result.Components);
        Assert.Equal(["test"], Assert.Single(result.Builds).Environments);
    }

    [Fact]
    public async Task ASearchWithTooManyResultsIsNotRead()
    {
        Hub.Override = x => x.RequestUri!.AbsolutePath != "/api/v1/component/identity" ? null : Count(SearchView.MaximumComponents + 1);

        var result = (await _host.GetAsync<SearchResult>("search?q=lib")).Content;

        Assert.Equal(SearchView.MaximumComponents + 1, result.TooMany);
        Assert.Single(Hub.Paths, x => x.StartsWith("/v1/component/identity", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OnlyOneSearchReadsComponentsAtATimeAndLeavingStopsIt()
    {
        var gate = new TaskCompletionSource();
        await _host.GetAsync<Overview>("overview");
        Hub.Slow = ("/v1/component/identity", gate.Task);
        var searched = new ConcurrentQueue<string>();
        Hub.Asked = x => searched.Enqueue(x.Query);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var first = _host.Client.GetAsync(new Uri("api/search?q=openssl", UriKind.Relative), stop.Token);
        await WaitForAsync(() => !searched.IsEmpty);
        var second = _host.GetAsync<SearchResult>("search?q=quill");
        using var stopWaiting = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var third = _host.Client.GetAsync(new Uri("api/search?q=umbra", UriKind.Relative), stopWaiting.Token);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Contains("openssl", Assert.Single(searched), StringComparison.Ordinal);

        // Whoever only waits can leave too
        await stopWaiting.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => third);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        await WaitForAsync(() => searched.Count == 2);
        await WaitForAsync(() => Hub.IsGivenUp);
        gate.SetResult();
        Assert.Empty((await second).Content.Components);
        Assert.DoesNotContain(searched, x => x.Contains("umbra", StringComparison.Ordinal));
    }

    /// <summary>The browser gives up later, and would say that the host cannot be reached.</summary>
    [Fact]
    public async Task ASearchThatWaitsTooLongSaysWhy()
    {
        var gate = new TaskCompletionSource();
        await _host.GetAsync<Overview>("overview");
        _host.Services.GetRequiredService<HubReader>().LongestSearchWait = TimeSpan.Zero;
        Hub.Slow = ("/v1/component/identity", gate.Task);
        var searched = new ConcurrentQueue<string>();
        Hub.Asked = x => searched.Enqueue(x.Query);

        var first = _host.GetAsync<SearchResult>("search?q=openssl");
        await WaitForAsync(() => !searched.IsEmpty);
        using var response = await _host.Client.GetAsync(new Uri("api/search?q=quill", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Another search is still running. Try again in a moment.", JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["reason"]!.GetValue<string>());
        Assert.Single(searched);

        // The place is not lost
        gate.SetResult();
        Assert.Empty((await first).Content.Components);
        Assert.Empty((await _host.GetAsync<SearchResult>("search?q=quill")).Content.Components);
    }

    /// <summary>Whoever typed the whole name cannot type more of it.</summary>
    [Theory]
    [InlineData("openssl", 1)]
    [InlineData("OpenSSL", 1)]
    [InlineData("pkg:deb/ubuntu/openssl", 1)]
    [InlineData("opens", 0)]
    public async Task ASearchWithManyResultsHasThoseWithExactlyThatName(string query, int expected)
    {
        var shop = Hub.AddBuild("CONTAINER", "registry.example.com/shop", "1.0", latest: true);
        Hub.AddComponent(shop, "openssl", "3.0", "pkg:deb/ubuntu/openssl@3.0?arch=amd64");
        for (var i = 0; i < SearchView.MaximumShown; i++)
        {
            Hub.AddComponent(shop, $"openssl-{i}", "3.0", $"pkg:deb/ubuntu/openssl-{i}@3.0");
        }

        var result = (await _host.GetAsync<SearchResult>($"search?q={Uri.EscapeDataString(query)}")).Content;

        Assert.Equal(SearchView.MaximumShown + 1, result.TooMany);
        Assert.Equal(Enumerable.Repeat("openssl", expected), result.Components.Select(x => x.Name));
    }

    /// <summary>The names of Maven and npm have a group, which people leave out.</summary>
    [Fact]
    public async Task ANameIsExactWithoutItsGroupToo()
    {
        var shop = Hub.AddBuild("APPLICATION", "shop", "1.0", latest: true);
        Hub.AddComponent(shop, "quill-core", "1.0", "pkg:maven/com.example/quill-core@1.0")["group"] = "com.example";
        for (var i = 0; i < SearchView.MaximumShown; i++)
        {
            Hub.AddComponent(shop, $"quill-core-{i}", "1.0", null);
        }

        var result = (await _host.GetAsync<SearchResult>("search?q=quill-core")).Content;

        Assert.Equal("com.example/quill-core", Assert.Single(result.Components).Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("%20ab%20")]
    public async Task AShortSearchIsRefused(string text) => Assert.Equal(HttpStatusCode.BadRequest, (await _host.SendAsync($"api/search?q={text}")).Status);

    [Fact]
    public async Task TheTextOfASearchCannotChangeTheRequest()
    {
        await _host.GetAsync<SearchResult>($"search?q={Uri.EscapeDataString("lib&excludeInactiveProjects=false#../x")}");

        Assert.Contains(Hub.Paths, x => x.Contains("&name=lib%26excludeInactiveProjects%3Dfalse%23..%2Fx&", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AVulnerabilityIsFoundUnderAllItsNames()
    {
        var orders = Hub.AddBuild("APPLICATION", "Orders", "1.0", tags: "env:test");
        var old = Hub.AddBuild("APPLICATION", "Orders", "0.9", active: false);
        Hub.Vulnerabilities["NVD/CVE-2026-1"] = (new JsonArray(new JsonObject { ["ghsaId"] = "GHSA-aaaa-bbbb-cccc" }), []);
        Hub.Vulnerabilities["GITHUB/GHSA-aaaa-bbbb-cccc"] = ([], [orders, old]);

        var hit = (await _host.GetAsync<SearchResult>("search?q=cve-2026-1")).Content.Vulnerability!;

        Assert.True(hit.IsKnown);
        Assert.Equal("test", Assert.Single(hit.Usage).Environment);
        Assert.Equal(1, hit.ObsoleteBuilds);
        // The search itself does not read all the builds again
        Assert.Equal(2, Hub.Paths.Count(x => x.StartsWith("/v1/project?", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task AVulnerabilityThatTheHubDoesNotKnowIsSaid()
    {
        var hit = (await _host.GetAsync<SearchResult>("search?q=CVE-2026-404")).Content.Vulnerability!;

        Assert.False(hit.IsKnown);
    }

    [Fact]
    public async Task HtmlInANameIsOnlyText()
    {
        const string Name = "<script>alert(1)</script>";
        var orders = Hub.AddBuild("APPLICATION", Name, "<b>1</b>", latest: true, tags: "env:<img src=x>");
        Hub.AddFinding(orders, Hub.AddComponent(orders, Name, "1", null), "CVE-2026-1", title: Name);

        foreach (var address in new[] { "api/overview", "api/vulnerabilities", "api/products", "api/environments", $"api/builds/{FakeHub.GetId(orders)}" })
        {
            using var response = await _host.Client.GetAsync(new Uri(address, UriKind.Relative), TestContext.Current.CancellationToken);
            var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

            Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
            Assert.DoesNotContain('<', body);
        }

        // And nothing is lost
        var overview = (await _host.GetAsync<Overview>("overview")).Content;
        Assert.Equal(Name, overview.Top.Single().ComponentName);
        Assert.Equal("<img src=x>", (await _host.GetAsync<EnvironmentDetail>($"environment?name={Uri.EscapeDataString("<img src=x>")}")).Content.Name);
    }

    [Theory]
    [InlineData("api/environment?name=nowhere")]
    [InlineData("api/vulnerability?vulnerability=CVE-2026-1&component=x")]
    [InlineData("api/builds/018f3f5e-5d0a-7c44-9f3b-5a7c1f0e2d11")]
    public async Task WhatTheHubDoesNotHaveIsNotFound(string address) => Assert.Equal(HttpStatusCode.NotFound, (await _host.SendAsync(address)).Status);

    private JsonObject AddBuild(string version, int day, int components, bool isActive = true, params string[] tags)
    {
        var build = Hub.AddBuild("APPLICATION", "Orders", version, active: isActive, tags: tags);
        build["lastBomImport"] = new DateTimeOffset(2025, 12, day, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        foreach (var number in Enumerable.Range(0, components))
        {
            Hub.AddComponent(build, $"Part{number}", "1.0", $"pkg:nuget/Part{number}@1.0");
        }

        return build;
    }

    private void Find(JsonObject project, string number = "CVE-2026-1", string severity = "HIGH", double score = 7.5) =>
        Hub.AddFinding(project, Hub.AddComponent(project, "Newtonsoft.Json", "12.0.1", Newtonsoft), number, severity, score);

    private static string Address(string vulnerability, string component) => $"vulnerability?vulnerability={vulnerability}&component={Uri.EscapeDataString(component)}";

    private static HttpResponseMessage Count(int total)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[{}]") };
        response.Headers.Add("X-Total-Count", total.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return response;
    }

    private static async Task WaitForAsync(Func<bool> isDone)
    {
        while (!isDone())
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }
}
