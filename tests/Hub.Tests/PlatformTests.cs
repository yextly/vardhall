using System.Net;
using System.Text.Json.Nodes;
using Google.Protobuf.WellKnownTypes;
using Yextly.Vardhall.Collector.Kubernetes;
using Yextly.Vardhall.Plugins.V1;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What a platform removes, with releases as Kubernetes and with days as a cloud. Today is 2026-01-01.</summary>
public sealed class PlatformTests : IAsyncLifetime
{
    private readonly PlatformPlugin _kubernetes = new("kubernetes", "Kubernetes", KubernetesApi.PurlPrefix);
    private readonly PlatformPlugin _cloud = new("invented-cloud", "Invented Cloud", "pkg:generic/invented-cloud/");
    private readonly SupportPlugin _dates = new();
    private TestHost? _host;

    public async ValueTask InitializeAsync()
    {
        Add(new KubernetesApi("policy", "v1beta1", "PodDisruptionBudget"), x => (x.Deprecated, x.Retired, x.Replacement, x.ReplacementSince, x.Link) = (Release("1.21"), Release("1.25"), "policy/v1", Release("1.21"), "https://guide.example.com/#v1-25"));
        Add(new KubernetesApi("example.k8s.io", "v1beta1", "Later"), x => x.Retired = Release("1.36"));
        Add(new KubernetesApi("", "v1", "Open"), x => x.Deprecated = Release("1.33"));
        await Task.WhenAll(_kubernetes.StartAsync(), _cloud.StartAsync(), _dates.StartAsync());
    }

    public async ValueTask DisposeAsync()
    {
        if (_host != null)
        {
            await _host.DisposeAsync();
        }

        await _kubernetes.DisposeAsync();
        await _cloud.DisposeAsync();
        await _dates.DisposeAsync();
    }

    [Theory]
    [InlineData(null, RetirementState.Leaving)]
    [InlineData("1.24", RetirementState.Leaving)]
    [InlineData("1.25", RetirementState.Gone)]
    [InlineData("v1.25.3", RetirementState.Gone)]
    // As a text it would be before 1.25
    [InlineData("1.100", RetirementState.Gone)]
    [InlineData("1.3", RetirementState.Leaving)]
    public async Task TheLowestReleaseDecidesWhatIsGone(string? lowest, RetirementState state)
    {
        await StartAsync(lowest);
        AddChart("1.0", true, new KubernetesApi("policy", "v1beta1", "PodDisruptionBudget"));

        var list = await GetKubernetesAsync();

        var item = Assert.Single(list.Items);
        Assert.Equal(("policy/v1beta1 PodDisruptionBudget", state, new MilestoneEntry("1.25", false), "policy/v1"), (item.Entry.Name, item.Entry.State, item.Entry.Retired, item.Entry.Replacement));
        Assert.Equal(("PodDisruptionBudget", "https://guide.example.com/#v1-25"), (item.Entry.Search, item.Entry.Link));
        Assert.Equal(1, list.Counts![state]);
        Assert.Equal((lowest != null, PlatformUse.Found), (list.IsGoneKnown, list.Use));
    }

    [Fact]
    public async Task TheSbomsOfTheClustersSayTheLowestRelease()
    {
        await StartAsync("1.40");
        AddChart("1.0", true, new KubernetesApi("example.k8s.io", "v1beta1", "Later"));
        var first = AddCluster("east", "1.35.6");
        AddCluster("west", "v1.37.1+k3s1");

        var before = await GetKubernetesAsync();
        Assert.Equal(("1.35", RetirementState.Leaving), (before.LowestRelease, before.Items[0].Entry.State));

        // The update of the lowest one
        first["isLatest"] = false;
        AddCluster("east", "1.36.0");
        _host!.Time.Now += Reading.HubReader.Lifetime + TimeSpan.FromSeconds(1);
        var after = await GetKubernetesAsync();
        Assert.Equal(("1.36", RetirementState.Gone), (after.LowestRelease, after.Items[0].Entry.State));
    }

    [Theory]
    [InlineData(null, "2026-01-01")]
    [InlineData("1.24", "2026-01-01")]
    // It is no release, although it looks like one
    [InlineData(null, "2026.12.28")]
    public async Task AClusterThatNobodyCanReadSaysNothing(string? configured, string version)
    {
        await StartAsync(configured);
        AddChart("1.0", true, new KubernetesApi("policy", "v1beta1", "PodDisruptionBudget"));
        AddCluster("east", "1.36.0");
        AddCluster("west", version);

        var list = await GetKubernetesAsync();

        Assert.Equal((configured, RetirementState.Leaving), (list.LowestRelease, list.Items[0].Entry.State));
    }

    [Fact]
    public async Task ALowerClusterCountsAlsoWhenAnotherOneCannotBeRead()
    {
        await StartAsync("1.33");
        AddCluster("east", "1.30.2");
        AddCluster("west", "unknown");

        Assert.Equal("1.30", (await GetKubernetesAsync()).LowestRelease);
    }

    [Fact]
    public async Task ALowerClusterCountsAlsoWhenOnlyTheCaseOfTheNamesDiffers()
    {
        await StartAsync(null);
        AddCluster("east", "1.36.0");
        AddCluster("East", "1.30.2");

        Assert.Equal("1.30", (await GetKubernetesAsync()).LowestRelease);
    }

    [Theory]
    [InlineData("pkg:generic/kubernetes-api/extra/", "Kubernetes")]
    [InlineData("pkg:generic/Invented-Cloud/", "Invented Cloud")]
    public async Task APlatformCannotTakeThePartsOfAnother(string prefix, string owner)
    {
        await using var plugin = new PlatformPlugin("another-cloud", "Another Cloud", prefix);
        await plugin.StartAsync();
        // First, where the order would let it win
        string[] plugins = owner == "Kubernetes" ? [plugin.Address, _kubernetes.Address] : [_cloud.Address, plugin.Address];
        _host = await TestHost.StartWithAsync(plugins, []);

        Assert.Null((await _host.GetAsync<RetirementList>("platforms/another-cloud")).Content.Counts);
        Assert.NotNull((await _host.GetAsync<RetirementList>(owner == "Kubernetes" ? "platforms/kubernetes" : "platforms/invented-cloud")).Content.Counts);
        var status = (await _host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content.Single(x => x.Name == "Another Cloud");
        Assert.Contains(owner, status.Reason, StringComparison.Ordinal);
        Assert.Equal((PluginState.Failed, true, false), (status.State, status.IsAnswerRefused, status.IsAnswerMissing));
    }

    [Fact]
    public async Task AFailedUploadCountsAlsoNextToAClusterWithAlmostTheSameName()
    {
        await StartAsync(null);
        AddCluster("East", "1.36.0");
        AddCluster("east", "1.30.0")["isLatest"] = false;

        Assert.Null((await GetKubernetesAsync()).LowestRelease);
    }

    /// <summary>What ran before the failed upload can still run. Only the last one of it, because the cluster left the others.</summary>
    [Theory]
    [InlineData(null, null)]
    [InlineData("1.34", "1.32")]
    [InlineData("1.31", "1.31")]
    public async Task AFailedUploadOfAClusterDoesNotRaiseTheLowestRelease(string? configured, string? expected)
    {
        await StartAsync(configured);
        AddChart("1.0", true, new KubernetesApi("example.k8s.io", "v1beta1", "Later"));
        var older = AddCluster("east", "1.30.0");
        older["isLatest"] = false;
        older["lastBomImport"] = older["lastBomImport"]!.GetValue<long>() - 1000;
        var old = AddCluster("east", "1.32.0");
        AddCluster("west", "1.36.0");
        // Dependency-Track makes the new entry the newest one before it reads the file
        old["isLatest"] = false;
        var failed = _host!.Hub.AddBuild("PLATFORM", "east", "1.33.0", latest: true);
        failed["classifier"] = null;
        failed["lastBomImport"] = null;

        var list = await GetKubernetesAsync();

        Assert.Equal((expected, RetirementState.Leaving), (list.LowestRelease, list.Items[0].Entry.State));
    }

    [Fact]
    public async Task AClusterThatIsGoneDoesNotCount()
    {
        await StartAsync(null);
        AddCluster("east", "1.32.0")["active"] = false;
        AddCluster("west", "1.36.0");

        Assert.Equal("1.36", (await GetKubernetesAsync()).LowestRelease);
    }

    [Fact]
    public async Task AProductWithThePrefixOfAPlatformKeepsItsDates()
    {
        _dates.Add("Quill", "pkg:generic/invented-cloud/quill", ("1", "2025-01-01"));
        await StartAsync(null);
        _host!.Hub.AddComponent(_host.Hub.AddBuild("APPLICATION", "shop", "1.0", latest: true), "quill", "1", "pkg:generic/invented-cloud/quill@1");

        Assert.Equal(1, (await _host.GetAsync<SupportList>("support?use=Newest")).Content.Counts![SupportState.Ended]);
        var list = (await _host.GetAsync<RetirementList>("platforms/invented-cloud")).Content;
        Assert.Equal((PlatformUse.Found, 0), (list.Use, list.NotListed));
    }

    [Fact]
    public async Task EntriesThatNobodyConfirmedForAMonthGetAWarning()
    {
        _cloud.Validity.ConfirmedAt = new DateTimeOffset(2025, 11, 20, 0, 0, 0, TimeSpan.Zero).ToTimestamp();
        await StartAsync("1.33");

        Assert.Equal("The entries of Invented Cloud are from 2025-11-20, so newer ones are missing.", Assert.Single((await _host!.GetAsync<RetirementList>("platforms/invented-cloud")).Problems));
    }

    [Fact]
    public async Task ASecondPlatformWithTheSameIdDoesNotHideHowOldTheFirstOneIs()
    {
        _cloud.Validity.ConfirmedAt = new DateTimeOffset(2025, 11, 20, 0, 0, 0, TimeSpan.Zero).ToTimestamp();
        await using var second = new PlatformPlugin("invented-cloud", "Second Cloud", "pkg:generic/second-cloud/");
        await second.StartAsync();
        _host = await TestHost.StartWithAsync([_cloud.Address, second.Address]);

        var problems = (await _host.GetAsync<RetirementList>("platforms/invented-cloud")).Problems;

        Assert.Equal(["The entries of Invented Cloud are from 2025-11-20, so newer ones are missing.", "The entries of one source are missing here, because of a mistake in the settings."], problems.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task APlatformWithTheIdOfAnotherPluginIsMissingWithAWord()
    {
        await using var second = new PlatformPlugin("dependency-track", "Second Cloud", "pkg:generic/second-cloud/");
        await second.StartAsync();
        _host = await TestHost.StartWithAsync([second.Address]);

        var answer = await _host.GetAsync<IReadOnlyList<PlatformLink>>("platforms");

        Assert.Empty(answer.Content);
        Assert.Equal("A platform can be missing, because of a mistake in the settings of the plugins.", Assert.Single(answer.Problems));
    }

    [Fact]
    public async Task APluginThatNeverAnsweredIsAProblemOfTheMenu()
    {
        // Nothing listens on the port of a plugin that has stopped
        var gone = new PlatformPlugin("other", "Other", "pkg:generic/other/");
        await gone.StartAsync();
        await gone.DisposeAsync();
        _host = await TestHost.StartWithAsync([_kubernetes.Address, gone.Address], []);

        var answer = await _host.GetAsync<IReadOnlyList<PlatformLink>>("platforms");

        Assert.Equal("kubernetes", Assert.Single(answer.Content).Id);
        Assert.Equal("A plugin has not answered yet, so a platform can be missing.", Assert.Single(answer.Problems));
    }

    [Fact]
    public async Task ADayEndsWhenItHasPassed()
    {
        AddCloud("ended", "2025-12-31");
        AddCloud("last-day", "2026-01-01");
        AddCloud("possible", "2025-01-01", isOnlyPossible: true);
        AddCloud("announced", null);
        await StartAsync("1.40");
        var application = _host!.Hub.AddBuild("APPLICATION", "shop", "1.0", latest: true);
        foreach (var name in new[] { "ended", "last-day", "possible", "announced", "stays" })
        {
            _host.Hub.AddComponent(application, name, "", $"pkg:generic/invented-cloud/{name}");
        }

        var list = (await _host.GetAsync<RetirementList>("platforms/invented-cloud")).Content;

        Assert.Equal(
            [("ended", RetirementState.Gone, false), ("possible", RetirementState.Leaving, true), ("last-day", RetirementState.Leaving, false), ("announced", RetirementState.Deprecated, false)],
            list.Items.Select(x => (x.Entry.Name, x.Entry.State, x.Entry.IsOnlyPossible)));
        // The release is the one of Kubernetes
        Assert.Equal((true, null, 1), (list.IsGoneKnown, list.LowestRelease, list.NotListed));
        Assert.Empty((await GetKubernetesAsync()).Items);
    }

    [Fact]
    public async Task TheListSaysWhoUsesAPartAndWhatIsNotInTheList()
    {
        await StartAsync("1.33");
        AddChart("1.0", false, new KubernetesApi("policy", "v1beta1", "PodDisruptionBudget"), new KubernetesApi("", "v1", "Open"));
        // The same kind in another version stays
        AddChart("2.0", true, new KubernetesApi("policy", "v1", "PodDisruptionBudget"), new KubernetesApi("example.k8s.io", "v1beta1", "Later"));

        var all = await GetKubernetesAsync();

        Assert.Equal("1.33", all.LowestRelease);
        Assert.Equal([RetirementState.Gone, RetirementState.Leaving, RetirementState.Deprecated], all.Items.Select(x => x.Entry.State));
        Assert.Equal(["shop-chart"], all.Items[0].Products.Select(x => x.Name));
        Assert.Equal([NewestState.Free, NewestState.Affected, NewestState.Free], all.Items.Select(x => x.Newest));
        Assert.Equal(1, all.NotListed);
        Assert.Equal("example.k8s.io/v1beta1 Later", Assert.Single((await GetKubernetesAsync("?use=Newest")).Items).Entry.Name);
        Assert.Empty((await GetKubernetesAsync("?use=InUse")).Items);
    }

    [Fact]
    public async Task TheListSaysWhetherTheBuildsHaveAnyChart()
    {
        await StartAsync("1.33");
        _host!.Hub.AddComponent(_host.Hub.AddBuild("APPLICATION", "shop", "1.0", latest: true), "Quill", "1", "pkg:nuget/Quill@1");

        Assert.Equal(PlatformUse.Nowhere, (await GetKubernetesAsync()).Use);
        Assert.Equal(PlatformUse.Nowhere, (await GetKubernetesAsync("?use=InUse")).Use);

        // Nothing of it goes away, and it was still checked
        AddChart("1.0", false, new KubernetesApi("apps", "v1", "Deployment"));
        AddChart("2.0", true, new KubernetesApi("apps", "v1", "Deployment"));
        _host.Time.Now += Reading.HubReader.Lifetime + TimeSpan.FromSeconds(1);

        Assert.Equal(PlatformUse.Found, (await GetKubernetesAsync()).Use);
        Assert.Equal(PlatformUse.Found, (await GetKubernetesAsync("?use=Newest")).Use);
        Assert.Equal(PlatformUse.OnlyInOthers, (await GetKubernetesAsync("?use=InUse")).Use);
        // The API counts only for the newest build, but the older one is a chart too
        var other = await GetKubernetesAsync("?use=Other");
        Assert.Equal((PlatformUse.Found, 0), (other.Use, other.NotListed));
        Assert.Equal(PlatformUse.Nowhere, (await _host.GetAsync<RetirementList>("platforms/invented-cloud")).Content.Use);
    }

    [Fact]
    public async Task ABuildThatCannotBeReadCouldBeAChart()
    {
        await StartAsync("1.33");
        var broken = _host!.Hub.AddBuild("APPLICATION", "shop", "1.0", latest: true);
        _host.Hub.AddComponent(_host.Hub.AddBuild("APPLICATION", "tools", "1.0", latest: true), "Quill", "1", "pkg:nuget/Quill@1");
        _host.Hub.Override = x => x.RequestUri!.AbsoluteUri.Contains($"component/project/{FakeHub.GetId(broken)}", StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.InternalServerError) : null;

        var answer = await _host.GetAsync<RetirementList>("platforms/kubernetes");

        Assert.Equal(PlatformUse.NotKnown, answer.Content.Use);
        Assert.Contains(answer.Problems, x => x.Contains("shop 1.0 could not be read", StringComparison.Ordinal));

        // A chart was found, so the page must not say that there is none
        AddChart("1.0", true, new KubernetesApi("apps", "v1", "Deployment"));
        _host.Time.Now += Reading.HubReader.Lifetime + TimeSpan.FromSeconds(1);
        Assert.Equal(PlatformUse.Found, (await GetKubernetesAsync()).Use);
        Assert.Equal(PlatformUse.OnlyInOthers, (await GetKubernetesAsync("?use=InUse")).Use);
    }

    [Fact]
    public async Task ThePageOfABuildShowsItsPlatformsAndCountsThemNotAsProducts()
    {
        _dates.Add("Quill", "pkg:nuget/Quill", ("1", "2027-01-01"));
        AddCloud("ended", "2025-12-31");
        await StartAsync("1.33");
        var chart = AddChart("1.0", true, new KubernetesApi("policy", "v1beta1", "PodDisruptionBudget"), new KubernetesApi("apps", "v1", "Deployment"));
        _host!.Hub.AddComponent(chart, "ended", "", "pkg:generic/invented-cloud/ended");

        var build = (await _host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(chart)}")).Content;

        Assert.Equal(["Kubernetes", "Invented Cloud"], build.Platforms.Select(x => x.Name));
        Assert.All(build.Platforms, x => Assert.Equal(RetirementState.Gone, Assert.Single(x.Entries).State));
        Assert.Equal((0, 0), (build.Support!.Rows.Count, build.Support.NotCovered));
        Assert.Equal(0, (await _host.GetAsync<SupportList>("support?use=Newest")).Content.NotCovered);
    }

    [Fact]
    public async Task APlatformThatDoesNotAnswerStaysInTheMenu()
    {
        _kubernetes.IsFailing = true;
        _dates.Add("Quill", "pkg:nuget/Quill", ("1", "2027-01-01"));
        await StartAsync("1.33");
        AddChart("1.0", true, new KubernetesApi("policy", "v1beta1", "PodDisruptionBudget"));

        Assert.Equal([new PlatformLink("kubernetes", "Kubernetes"), new PlatformLink("invented-cloud", "Invented Cloud")], (await _host!.GetAsync<IReadOnlyList<PlatformLink>>("platforms")).Content);
        var answer = await _host.GetAsync<RetirementList>("platforms/kubernetes");
        Assert.Equal(("Kubernetes", null), (answer.Content.Platform, answer.Content.Counts));
        Assert.Contains("The entries of Kubernetes are not known, because they could not be read.", answer.Problems);
        // The others work without it, and its APIs are still no products
        var cloud = await _host.GetAsync<RetirementList>("platforms/invented-cloud");
        Assert.NotNull(cloud.Content.Counts);
        Assert.Empty(cloud.Problems);
        var support = await _host.GetAsync<SupportList>("support?use=Newest");
        Assert.Equal(0, support.Content.NotCovered);
        Assert.Empty(support.Problems);
        var status = (await _host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content.Single(x => x.Name == "Kubernetes");
        Assert.Equal(PluginState.Failed, status.State);
        Assert.Equal([PluginContent.Retirements], status.Contents);
    }

    [Theory]
    [InlineData("two with one id")]
    [InlineData("a wrong day")]
    [InlineData("a wrong release")]
    [InlineData("an empty milestone")]
    [InlineData("a part of another platform")]
    [InlineData("no platform")]
    [InlineData("a prefix for all products")]
    [InlineData("a prefix for all products of a type")]
    [InlineData("a prefix inside another platform")]
    public async Task AnAnswerWithAMistakeIsNotUsed(string mistake)
    {
        AddCloud("ended", "2025-12-31");
        AddCloud("other", "2025-12-31");
        var other = _cloud.Retirements[1];
        switch (mistake)
        {
            case "two with one id": other.Id = "ended"; break;
            case "a wrong day": other.Retired = new Milestone { Day = "2026-02-30" }; break;
            case "a wrong release": other.Retired = Release("next"); break;
            case "an empty milestone": other.Retired = new Milestone(); break;
            case "a part of another platform": other.Purl = "pkg:nuget/Quill"; break;
            case "no platform": _cloud.Prefix = null; break;
            case "a prefix for all products of a type": _cloud.Prefix = "pkg:generic/"; break;
            case "a prefix inside another platform": (_cloud.Prefix, _) = (KubernetesApi.PurlPrefix + "cloud/", _cloud.Retirements.RemoveAll(_ => true)); break;
            default: _cloud.Prefix = "pkg:"; break;
        }

        await StartAsync(null);

        Assert.Null((await _host!.GetAsync<RetirementList>("platforms/invented-cloud")).Content.Counts);
        Assert.NotNull((await GetKubernetesAsync()).Counts);
    }

    [Theory]
    [InlineData("invented/cloud")]
    [InlineData("..")]
    [InlineData("Cloud")]
    public async Task AnIdThatFitsIntoNoAddressIsRefused(string id)
    {
        await using var plugin = new PlatformPlugin(id, "Another Cloud", "pkg:generic/another-cloud/");
        await plugin.StartAsync();
        _host = await TestHost.StartWithAsync([_cloud.Address, plugin.Address], []);

        Assert.Equal([new PlatformLink("invented-cloud", "Invented Cloud")], (await _host.GetAsync<IReadOnlyList<PlatformLink>>("platforms")).Content);
        var status = (await _host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content.Single(x => x.Name == "Another Cloud");
        Assert.Equal(PluginState.NotUsed, status.State);
        Assert.Contains("The id of a platform", status.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ThePartsOfAnOlderPluginAreLeftOut()
    {
        // It sent the APIs of Kubernetes with the dates, in a field that is reserved now
        _dates.Others.Add(LifecyclePart.Parser.ParseFrom([0x22, 0x00]));
        _dates.Add("Quill", "pkg:nuget/Quill", ("1", "2027-01-01"));
        await StartAsync(null);
        _host!.Hub.AddComponent(_host.Hub.AddBuild("APPLICATION", "shop", "1.0", latest: true), "Quill", "1", "pkg:nuget/Quill@1");

        var answer = await _host.GetAsync<SupportList>("support?use=Newest");

        Assert.Empty(answer.Problems);
        Assert.NotNull(answer.Content.Counts);
    }

    [Fact]
    public async Task ALinkIsShownOnlyWithHttps()
    {
        AddCloud("ended", "2025-12-31");
        _cloud.Retirements[0].Link = "javascript:alert(1)";
        await StartAsync(null);
        _host!.Hub.AddComponent(_host.Hub.AddBuild("APPLICATION", "shop", "1.0", latest: true), "ended", "", "pkg:generic/invented-cloud/ended");

        Assert.Null(Assert.Single((await _host.GetAsync<RetirementList>("platforms/invented-cloud")).Content.Items).Entry.Link);
    }

    [Fact]
    public async Task APlatformWithoutAPluginHasNoPage()
    {
        await StartAsync(null);

        Assert.Equal(HttpStatusCode.NotFound, (await _host!.Client.GetAsync(new Uri("api/platforms/another", UriKind.Relative), TestContext.Current.CancellationToken)).StatusCode);
    }

    [Theory]
    [InlineData("newest")]
    [InlineData("33")]
    [InlineData("1.33.1.1")]
    public void AWrongReleaseStopsTheStart(string value)
    {
        var problem = Assert.Throws<WebHostException>(() => WebHost.Create(["--plugins", _kubernetes.Address, .. TestHost.WithoutSignIn, "--kubernetes-version", value]));

        Assert.Contains("--kubernetes-version", problem.Message, StringComparison.Ordinal);
    }

    private static Milestone Release(string release) => new() { Release = release };

    private void Add(KubernetesApi api, Action<Retirement> change)
    {
        var retirement = new Retirement { Id = api.ToString(), Name = api.ToString(), Purl = api.Purl };
        change(retirement);
        _kubernetes.Retirements.Add(retirement);
    }

    private void AddCloud(string name, string? lastDay, bool isOnlyPossible = false) => _cloud.Retirements.Add(new Retirement
    {
        Id = name,
        Name = name,
        Purl = $"pkg:generic/invented-cloud/{name}",
        IsOnlyPossible = isOnlyPossible,
        Retired = lastDay == null ? null : new Milestone { Day = lastDay },
    });

    private async Task StartAsync(string? lowest) =>
        _host = await TestHost.StartWithAsync([_kubernetes.Address, _cloud.Address, _dates.Address], lowest == null ? [] : ["--kubernetes-version", lowest]);

    private async Task<RetirementList> GetKubernetesAsync(string filter = "") => (await _host!.GetAsync<RetirementList>($"platforms/kubernetes{filter}")).Content;

    private JsonObject AddCluster(string name, string version)
    {
        var cluster = _host!.Hub.AddBuild("PLATFORM", name, version, latest: true);
        cluster["purl"] = $"pkg:k8s/k8s.io%2Fkubernetes@{version}";
        return cluster;
    }

    private JsonObject AddChart(string version, bool isLatest, params KubernetesApi[] apis)
    {
        var chart = _host!.Hub.AddBuild("APPLICATION", "shop-chart", version, latest: isLatest);
        foreach (var api in apis)
        {
            _host.Hub.AddComponent(chart, api.Kind, api.Version, api.Purl);
        }

        return chart;
    }
}
