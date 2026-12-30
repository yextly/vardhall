using System.Net;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Tests;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>"vardhall ls" through the hub and the plugin, up to a fake Dependency-Track.</summary>
public sealed class ListCommandTests : IAsyncLifetime
{
    private const string Shop = "registry.example.com/web/shop";
    private const string Reports = "registry.example.com/web/reports";
    private const string Ingress = "registry.example.com/ingress";
    private const string Test = "env:contoso/test";

    private readonly TemporaryFolder _folder = new();
    private readonly StringWriter _output = new() { NewLine = "\n" };
    private readonly StringWriter _error = new() { NewLine = "\n" };
    private CommandHost _host = null!;

    private FakeHub Hub => _host.Hub;

    public async ValueTask InitializeAsync() => _host = await CommandHost.StartAsync();

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _output.Dispose();
        _error.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public async Task AnEnvironmentShowsEverythingInIt()
    {
        AddExample();

        Assert.Equal(
            """
            environments/contoso/test
              clusters/Cluster-1
                containers/registry.example.com/ingress/4.2.0
              bundles/contoso-suite/7.1
                containers/registry.example.com/web/shop/1.4.0
                  applications/shop-cart/3.1.0
                  applications/shop-reports/2.0.0  (no SBOM)

            """,
            await ShowAsync("environments/contoso/test"));
        Assert.Equal(
            """
            clusters/Cluster-1
              containers/registry.example.com/ingress/4.2.0

            """,
            await ShowAsync("clusters/cluster-1"));
        Assert.Equal(
            """
            bundles/contoso-suite/7.0  (inactive)
              containers/registry.example.com/web/shop/1.3.0  (no SBOM)
                applications/shop-cart/3.1.0

            """,
            await ShowAsync("bundles/contoso-suite/7.0"));
    }

    [Fact]
    public async Task TheHoldersLeadFromAnApplicationToTheEnvironment()
    {
        AddExample();

        Assert.Equal(
            """
            applications/shop-cart/3.1.0
              containers/registry.example.com/web/shop/1.3.0  (no SBOM)
                bundles/contoso-suite/7.0  (inactive)
              containers/registry.example.com/web/shop/1.4.0
                bundles/contoso-suite/7.1
                  environments/contoso/test

            """,
            await ShowAsync("applications/shop-cart/3.1.0", holders: true));
        Assert.Equal(
            """
            containers/registry.example.com/ingress/4.2.0
              clusters/Cluster-1
                environments/contoso/test

            """,
            await ShowAsync("containers/registry.example.com/ingress/4.2.0", holders: true));
        Assert.Equal("environments/contoso/test\nNothing in the hub leads to it.\n", await ShowAsync("environments/contoso/test", holders: true));
    }

    [Fact]
    public async Task AFolderListsItsItems()
    {
        AddExample();
        Hub.AddBuild("CONTAINER", Shop, "2.0", tags: "env:contoso/production");
        Hub.AddBuild("CONTAINER", Shop, "3.0", tags: "env:contoso-other");

        Assert.Equal("environments/contoso/production\nenvironments/contoso/test\n", await ShowAsync("environments/Contoso/"));
        // The cluster has a tag as if it was one
        Assert.Equal("environments/contoso-other\nenvironments/contoso/production\nenvironments/contoso/test\n", await ShowAsync("environments/"));
        Assert.Equal("clusters/Cluster-1\n", await ShowAsync("clusters/"));
        Assert.Equal("bundles/contoso-suite/7.0  (inactive)\nbundles/contoso-suite/7.1\n", await ShowAsync("bundles/contoso-suite/"));
        Assert.Equal("applications/shop-cart/3.1.0\napplications/shop-reports/2.0.0  (no SBOM)\n", await ShowAsync("applications/"));
    }

    [Fact]
    public async Task ABundleIsShownOnlyWhereAllOfItRuns()
    {
        Hub.AddBuild("CONTAINER", Shop, "1.4.0", tags: Test);
        Hub.Server.AddBundle("contoso-suite", "7.1", (Shop, "1.4.0", [("shop-cart", "3.1.0")]), (Reports, "2.0", []));

        // The application still belongs to it
        Assert.Equal("environments/contoso/test\n  containers/registry.example.com/web/shop/1.4.0\n    applications/shop-cart/3.1.0  (no SBOM)\n", await ShowAsync("environments/contoso/test"));

        // The other container is known only from the file of the environment
        await LinkAsync((Shop, "1.4.0"), (Reports, "2.0"));

        Assert.Equal(
            """
            environments/contoso/test
              clusters/cluster-1  (no SBOM)
              bundles/contoso-suite/7.1
                containers/registry.example.com/web/reports/2.0  (no SBOM)
                containers/registry.example.com/web/shop/1.4.0
                  applications/shop-cart/3.1.0  (no SBOM)

            """,
            await ShowAsync("environments/contoso/test"));
        Assert.Equal("containers/registry.example.com/web/reports/2.0  (no SBOM)\n  bundles/contoso-suite/7.1\n    environments/contoso/test\n", await ShowAsync($"containers/{Reports}/2.0", holders: true));
    }

    [Fact]
    public async Task WhatNobodyCanExplainIsNamed()
    {
        // Another version of the container ships something, and the application has a tag that no container explains
        Hub.AddBuild("CONTAINER", Shop, "9.0", tags: Test);
        Hub.AddBuild("APPLICATION", "shop-cart", "2.0", tags: Test);
        Hub.Server.AddBundle("contoso-suite", "7.1", (Shop, "1.4.0", [("shop-cart", "3.1.0")]), (Reports, "1.0", [("shop-cart", "2.0")]));

        Assert.Equal(
            """
            environments/contoso/test
              containers/registry.example.com/web/shop/9.0  (applications not known)
              applications/shop-cart/2.0

            """,
            await ShowAsync("environments/contoso/test"));
        Assert.Contains("\n  environments/contoso/test\n", await ShowAsync("applications/shop-cart/2.0", holders: true), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnApplicationWithoutABundleSaysThatItsPlaceIsNotKnown()
    {
        Hub.AddBuild("APPLICATION", "desktop", "1.0/beta");

        Assert.Equal("applications/desktop/1.0%2Fbeta\nNothing in the hub leads to it. An application can also run outside of the containers that the hub knows.\n", await ShowAsync("applications/desktop/1.0%2Fbeta", holders: true));
    }

    [Fact]
    public async Task NamesThatDifferOnlyInTheirCaseAreFoundByTheExactOne()
    {
        Hub.AddBuild("APPLICATION", "Desktop", "1.0");
        Hub.AddBuild("APPLICATION", "desktop", "1.0");

        Assert.Equal("applications/desktop/1.0\n", await ShowAsync("applications/desktop/1.0"));
        Assert.Equal("applications/Desktop/1.0\napplications/desktop/1.0\n", await ShowAsync("applications/DESKTOP/1.0"));
    }

    [Theory]
    [InlineData("bundles/contoso-suite", "Write bundles/contoso-suite/ for all its versions")]
    [InlineData("/bundles/contoso-suite/7.1", "does not start with")]
    [InlineData("bundle/contoso-suite/7.1", "and not with \"bundle\"")]
    public async Task AWrongPathNeverReachesTheHub(string path, string expected)
    {
        Assert.Equal(ListCommand.Failed, await RunAsync(path));

        Assert.StartsWith("Nothing is shown. ", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains(expected, _error.ToString(), StringComparison.Ordinal);
        Assert.Empty(_output.ToString());
        Assert.Empty(Hub.Paths);
    }

    [Theory]
    [InlineData("containers/registry.example.com/web/shop", "containers/registry.example.com/web/shop has no version. Write containers/registry.example.com/web/shop/ for all its versions")]
    [InlineData("bundles/contoso-suite/8.0", "bundles/contoso-suite/ has the other versions.")]
    [InlineData("environments/cluster-1", "but there is clusters/Cluster-1.")]
    [InlineData("applications/contoso-suite/7.1", "but there is bundles/contoso-suite/7.1.")]
    [InlineData("applications/web/desk", "Write applications/web/desk/ for all its versions.")]
    [InlineData("applications/nothing/1", "applications/ has all of this kind.")]
    [InlineData("applications/nothing/", "There is nothing in applications/nothing/.")]
    public async Task WhatIsNotThereIsExplained(string path, string expected)
    {
        AddExample();
        Hub.AddBuild("APPLICATION", "web/desk", "1")["version"] = null;

        Assert.Equal(ListCommand.Failed, await RunAsync(path));

        Assert.Contains(expected, _error.ToString(), StringComparison.Ordinal);
        Assert.Empty(_output.ToString());
    }

    [Fact]
    public async Task AFolderHasNoHolders()
    {
        AddExample();

        Assert.Equal(ListCommand.Failed, await RunAsync("bundles/contoso-suite/", holders: true));

        Assert.Contains("is a folder", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AClusterStaysInItsEnvironmentsAfterAnUpdateOfKubernetes()
    {
        AddCluster("cluster-1", "1.33.4", false, "env:cluster-1", Test);
        // Nobody marked the new release yet
        AddCluster("cluster-1", "1.34.0", true)["active"] = false;
        Hub.AddBuild("CONTAINER", Ingress, "4.2.0", tags: ["env:cluster-1", Test]);

        // The note comes from the newest release
        Assert.Equal("environments/contoso/test\n  clusters/cluster-1  (inactive)\n    containers/registry.example.com/ingress/4.2.0\n", await ShowAsync("environments/contoso/test"));
        Assert.Equal("clusters/cluster-1  (inactive)\n  environments/contoso/test\n", await ShowAsync("clusters/cluster-1", holders: true));
    }

    [Fact]
    public async Task ABundleCanRunPartlyInTheCluster()
    {
        AddCluster("cluster-1", "1.33.4", true, "env:cluster-1", Test);
        Hub.AddBuild("CONTAINER", Ingress, "4.2.0", tags: "env:cluster-1");
        Hub.AddBuild("CONTAINER", Shop, "1.4.0", tags: Test);
        Hub.Server.AddBundle("contoso-suite", "7.1", (Ingress, "4.2.0", []), (Shop, "1.4.0", []));

        Assert.Equal(
            """
            environments/contoso/test
              clusters/cluster-1
                containers/registry.example.com/ingress/4.2.0
              bundles/contoso-suite/7.1
                containers/registry.example.com/ingress/4.2.0
                containers/registry.example.com/web/shop/1.4.0

            """,
            await ShowAsync("environments/contoso/test"));
    }

    [Fact]
    public async Task WhatIsInTheClusterIsNotRepeatedInTheEnvironment()
    {
        AddCluster("cluster-1", "1.33.4", true, "env:cluster-1", Test);
        Hub.AddBuild("CONTAINER", Ingress, "4.2.0", tags: ["env:cluster-1", Test]);
        Hub.AddBuild("APPLICATION", "agent", "1.0", tags: ["env:cluster-1", Test]);
        // Its container has only the tag of the cluster
        Hub.AddBuild("CONTAINER", Reports, "2.0", tags: "env:cluster-1");
        Hub.AddBuild("APPLICATION", "shop-reports", "2.0", tags: Test);
        Hub.Server.AddBundle("platform", "1.0", (Ingress, "4.2.0", []), (Reports, "2.0", [("shop-reports", "2.0")]));

        Assert.Equal(
            """
            environments/contoso/test
              clusters/cluster-1
                bundles/platform/1.0
                  containers/registry.example.com/ingress/4.2.0
                  containers/registry.example.com/web/reports/2.0
                    applications/shop-reports/2.0
                applications/agent/1.0

            """,
            await ShowAsync("environments/contoso/test"));
    }

    [Fact]
    public async Task AnInactiveBundleRunsNowhere()
    {
        Hub.AddBuild("CONTAINER", Shop, "1.4.0", tags: Test);
        Hub.Server.AddBundle("contoso-suite", "7.1", (Shop, "1.4.0", []))["active"] = false;

        Assert.Equal("environments/contoso/test\n  containers/registry.example.com/web/shop/1.4.0\n", await ShowAsync("environments/contoso/test"));
        Assert.Equal("bundles/contoso-suite/7.1  (inactive)\nNothing in the hub leads to it.\n", await ShowAsync("bundles/contoso-suite/7.1", holders: true));
    }

    [Fact]
    public async Task AFailedUploadIsNoSecondItem()
    {
        // Somebody set the tag in Dependency-Track
        var failed = Hub.AddBuild("CONTAINER", Shop, "1.4.0", tags: Test);
        (failed["classifier"], failed["lastBomImport"]) = (null, null);
        Hub.Server.AddBundle("contoso-suite", "7.1", (Shop, "1.4.0", []));

        Assert.Equal("containers/registry.example.com/web/shop/1.4.0  (no SBOM)\n", await ShowAsync("containers/"));
        Assert.Equal("environments/contoso/test\n  bundles/contoso-suite/7.1\n    containers/registry.example.com/web/shop/1.4.0  (no SBOM)\n", await ShowAsync("environments/contoso/test"));
        Assert.Equal(ListCommand.Failed, await RunAsync("applications/"));
    }

    [Fact]
    public async Task ANameCannotChangeTheTerminal()
    {
        Hub.Server.AddBundle("contoso-suite", "7.1", (Shop, "1.4.0", [("a\u001b[31mred", "1")]));

        Assert.Equal("applications/a%1B[31mred/1  (no SBOM)\n", await ShowAsync("applications/"));
        Assert.Equal("applications/a%1B[31mred/1  (no SBOM)\n", await ShowAsync("applications/a%1B[31mred/1"));
    }

    [Fact]
    public async Task TheHoldersAreExactlyWhereAnItemIsShown()
    {
        // As odd as Dependency-Track allows
        AddExample();
        AddCluster("cluster-1", "1.35.0", true, "env:cluster-1", "env:contoso/other");
        Hub.AddBuild("APPLICATION", "Shop-Cart", "3.1.0", tags: "env:contoso/other");
        Hub.AddBuild("CONTAINER", Reports, "2.0", tags: "env:cluster-1");
        Hub.AddBuild("CONTAINER", "registry.example.com/WEB/shop", "1.4.0", tags: "env:contoso/other");
        Hub.Server.AddBundle("Contoso-Suite", "7.1", (Reports, "2.0", [("shop-cart", "3.1.0")]), (Ingress, "4.2.0", []));
        Hub.Server.AddBundle("empty", "1");
        var failed = Hub.AddBuild("CONTAINER", "registry.example.com/failed", "1", tags: "env:contoso/other");
        (failed["classifier"], failed["lastBomImport"]) = (null, null);
        Hub.Server.AddBundle("failed", "1", ("registry.example.com/failed", "1", []));
        var inside = new List<(string Outer, string Inner)>();
        var holders = new List<(string Outer, string Inner)>();

        var paths = new List<string>();
        foreach (var folder in new[] { "environments/", "clusters/", "bundles/", "containers/", "applications/" })
        {
            paths.AddRange((await ReadAsync(folder, false)).Select(x => x.Path));
        }

        Assert.Equal(paths.Distinct(StringComparer.Ordinal), paths);
        foreach (var path in paths)
        {
            var item = Assert.Single(await ReadAsync(path, false));
            Assert.Equal(path, item.Path);
            inside.AddRange(item.Items.Select(x => (path, x.Path)));
            holders.AddRange(Assert.Single(await ReadAsync(path, true)).Items.Select(x => (x.Path, path)));
        }

        Assert.True(inside.Count > 10);
        Assert.Equal(inside.Order(), holders.Order());
    }

    [Fact]
    public async Task WithoutTheBuildsNothingIsShown()
    {
        AddExample();
        Hub.Override = _ => FakeHub.Refuse(HttpStatusCode.InternalServerError);

        Assert.Equal(ListCommand.Failed, await RunAsync("environments/contoso/test"));

        Assert.StartsWith("Nothing is shown. ", _error.ToString(), StringComparison.Ordinal);
        Assert.Empty(_output.ToString());
    }

    [Theory]
    [InlineData("api/v1/items")]
    [InlineData("api/v1/items?path=bundles")]
    [InlineData("api/v1/items?path=/bundles/a/1")]
    public async Task TheHubRefusesAWrongPathToo(string address)
    {
        using var response = await _host.Client.GetAsync(new Uri(address, UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("bundles/contoso-suite/7.1", JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["reason"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    private async Task<IReadOnlyList<ItemEntry>> ReadAsync(string path, bool holders) =>
        (await _host.CreateClient().ListAsync(ItemPath.Parse(path), holders, TestContext.Current.CancellationToken)).Items;

    private JsonObject AddCluster(string name, string version, bool latest, params string[] tags)
    {
        var cluster = Hub.AddBuild("PLATFORM", name, version, latest, tags: tags);
        cluster["purl"] = $"pkg:k8s/k8s.io%2Fkubernetes@{version}";
        return cluster;
    }

    // The example of the documentation
    private void AddExample()
    {
        AddCluster("Cluster-1", "1.33.4", true, "env:cluster-1", Test);
        Hub.AddBuild("CONTAINER", Ingress, "4.2.0", tags: ["env:cluster-1", Test]);
        Hub.AddBuild("CONTAINER", Shop, "1.4.0", tags: Test);
        Hub.AddBuild("APPLICATION", "shop-cart", "3.1.0");
        Hub.Server.AddBundle("contoso-suite", "7.0", (Shop, "1.3.0", [("shop-cart", "3.1.0")]))["active"] = false;
        Hub.Server.AddBundle("contoso-suite", "7.1", (Shop, "1.4.0", [("shop-cart", "3.1.0"), ("shop-reports", "2.0.0")]));
    }

    private async Task LinkAsync(params (string Name, string Version)[] containers)
    {
        _host.Time.Now = EnvironmentFile.Now;
        _folder.Write("test.json", EnvironmentFile.Create("contoso/test", "cluster-1", containers).ToJsonString());
        using var output = new StringWriter();
        Assert.True(await LinkCommand.RunAsync(_host.CreateClient(), "environments/contoso/test", [], new FileInfo(_folder.GetPath("test.json")), null, false, output, output, TestContext.Current.CancellationToken) != LinkCommand.Failed, output.ToString());
    }

    private async Task<string> ShowAsync(string path, bool holders = false)
    {
        _output.GetStringBuilder().Clear();
        Assert.True(await RunAsync(path, holders) == ListCommand.Done, _error.ToString());
        return TreeText.RemoveTimes(_output.ToString());
    }

    private Task<int> RunAsync(string path, bool holders = false) =>
        ListCommand.RunAsync(_host.CreateClient(), path, holders, _output, _error, TestContext.Current.CancellationToken);
}
