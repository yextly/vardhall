using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Kubernetes;
using Yextly.Vardhall.Plugins.V1;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>Which APIs of Kubernetes go away.</summary>
public sealed class ApiTests : IAsyncLifetime
{
    private readonly SupportPlugin _plugin = new();
    private TestHost? _host;

    public async ValueTask InitializeAsync()
    {
        _plugin.Apis.Add(new DeprecatedApi { Group = "policy", Version = "v1beta1", Kind = "PodDisruptionBudget", DeprecatedIn = "1.21", RemovedIn = "1.25", Replacement = "policy/v1", ReplacementSince = "1.21" });
        _plugin.Apis.Add(new DeprecatedApi { Group = "example.k8s.io", Version = "v1beta1", Kind = "Later", RemovedIn = "1.36" });
        _plugin.Apis.Add(new DeprecatedApi { Version = "v1", Kind = "Open", DeprecatedIn = "1.33" });
        await _plugin.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_host != null)
        {
            await _host.DisposeAsync();
        }

        await _plugin.DisposeAsync();
    }

    [Theory]
    [InlineData(null, ApiState.Leaving)]
    [InlineData("1.24", ApiState.Leaving)]
    [InlineData("1.25", ApiState.Gone)]
    [InlineData("v1.25.3", ApiState.Gone)]
    // As a text it would be before 1.25
    [InlineData("1.100", ApiState.Gone)]
    [InlineData("1.3", ApiState.Leaving)]
    public async Task TheLowestReleaseDecidesWhatIsGone(string? lowest, ApiState state)
    {
        await StartAsync(lowest);
        AddChart("1.0", true, new KubernetesApi("policy", "v1beta1", "PodDisruptionBudget"));

        var list = (await _host!.GetAsync<ApiList>("kubernetes-apis")).Content;

        var item = Assert.Single(list.Items);
        Assert.Equal(("policy/v1beta1 PodDisruptionBudget", state, "1.25", "policy/v1"), (item.Entry.Name, item.Entry.State, item.Entry.RemovedIn, item.Entry.Replacement));
        Assert.Equal(1, list.Counts![state]);
    }

    [Fact]
    public async Task TheListSaysWhoUsesAnApiAndWhatIsNotInTheList()
    {
        await StartAsync("1.33");
        AddChart("1.0", false, new KubernetesApi("policy", "v1beta1", "PodDisruptionBudget"), new KubernetesApi("", "v1", "Open"));
        // The same kind in another version stays
        AddChart("2.0", true, new KubernetesApi("policy", "v1", "PodDisruptionBudget"), new KubernetesApi("example.k8s.io", "v1beta1", "Later"));

        var all = (await _host!.GetAsync<ApiList>("kubernetes-apis")).Content;

        Assert.Equal("1.33", all.LowestRelease);
        Assert.Equal([ApiState.Gone, ApiState.Leaving, ApiState.Deprecated], all.Items.Select(x => x.Entry.State));
        Assert.Equal(["shop-chart"], all.Items[0].Products);
        Assert.Equal([NewestState.Free, NewestState.Affected, NewestState.Free], all.Items.Select(x => x.Newest));
        Assert.Equal(1, all.NotListed);
        Assert.Equal("example.k8s.io/v1beta1 Later", Assert.Single((await _host!.GetAsync<ApiList>("kubernetes-apis?use=Newest")).Content.Items).Entry.Name);
        Assert.Empty((await _host!.GetAsync<ApiList>("kubernetes-apis?use=InUse")).Content.Items);
    }

    [Theory]
    [InlineData(false, new[] { PluginContent.KubernetesApis })]
    [InlineData(true, new[] { PluginContent.SupportDates, PluginContent.KubernetesApis })]
    public async Task ThePluginsPageSaysThatAPluginGivesApis(bool hasProducts, PluginContent[] expected)
    {
        if (hasProducts)
        {
            _plugin.Add("Quill", "pkg:nuget/Quill", ("1", "2027-01-01"));
        }

        await StartAsync("1.33");
        await _host!.GetAsync<ApiList>("kubernetes-apis");

        Assert.Equal(expected, (await _host!.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content.Single(x => x.Name == "Invented dates").Contents);
    }

    [Fact]
    public async Task ThePageOfABuildShowsItsApisAndCountsThemNotAsProducts()
    {
        _plugin.Add("Quill", "pkg:nuget/Quill", ("1", "2027-01-01"));
        await StartAsync("1.33");
        var chart = AddChart("1.0", true, new KubernetesApi("policy", "v1beta1", "PodDisruptionBudget"), new KubernetesApi("apps", "v1", "Deployment"));

        var build = (await _host!.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(chart)}")).Content;

        Assert.Equal(ApiState.Gone, Assert.Single(build.Apis).State);
        Assert.Equal((0, 0), (build.Support!.Rows.Count, build.Support.NotCovered));
        Assert.Equal(0, (await _host!.GetAsync<SupportList>("support?use=Newest")).Content.NotCovered);
    }

    /// <summary>One of the two plugins can work without the other.</summary>
    [Fact]
    public async Task WithoutAListNothingIsKnown()
    {
        _plugin.Apis.Clear();
        _plugin.Add("Quill", "pkg:nuget/Quill", ("1", "2027-01-01"));
        await StartAsync("1.33");
        AddChart("1.0", true, new KubernetesApi("policy", "v1beta1", "PodDisruptionBudget"));

        Assert.Null((await _host!.GetAsync<ApiList>("kubernetes-apis")).Content.Counts);
        Assert.NotNull((await _host!.GetAsync<SupportList>("support")).Content.Counts);
    }

    [Fact]
    public async Task WithoutDatesTheListStillWorks()
    {
        await StartAsync(null);
        AddChart("1.0", true, new KubernetesApi("policy", "v1beta1", "PodDisruptionBudget"));

        Assert.NotNull((await _host!.GetAsync<ApiList>("kubernetes-apis")).Content.Counts);
        Assert.Null((await _host!.GetAsync<SupportList>("support")).Content.Counts);
    }

    [Theory]
    [InlineData("newest")]
    [InlineData("33")]
    [InlineData("1.33.1.1")]
    public void AWrongReleaseStopsTheStart(string value)
    {
        var problem = Assert.Throws<WebHostException>(() => WebHost.Create(["--plugins", _plugin.Address, .. TestHost.WithoutSignIn, "--kubernetes-version", value]));

        Assert.Contains("--kubernetes-version", problem.Message, StringComparison.Ordinal);
    }

    private async Task StartAsync(string? lowest) => _host = await TestHost.StartWithAsync([_plugin.Address], lowest == null ? [] : ["--kubernetes-version", lowest]);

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
