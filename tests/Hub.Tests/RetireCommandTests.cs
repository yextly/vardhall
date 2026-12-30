using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Tests;
using Yextly.Vardhall.Collector.Uploads;
using Yextly.Vardhall.Hub.Links;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>"vardhall retire" through the hub and the plugin, up to a fake Dependency-Track. The expiry only counts here.</summary>
public sealed class RetireCommandTests : IAsyncLifetime
{
    private const string Test = "environments/contoso/test";
    private const string Shop = $"containers/{EnvironmentFile.Shop}/2.0";

    private readonly StringWriter _output = new() { NewLine = "\n" };
    private readonly StringWriter _error = new() { NewLine = "\n" };
    private readonly Dictionary<string, System.Text.Json.Nodes.JsonObject> _builds = [];
    private CommandHost _host = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await CommandHost.StartAsync();
        _builds["shop"] = _host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0");
        _builds["newest shop"] = _host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "9.0", latest: true);
        _builds["6.0"] = _host.Hub.Server.AddBundle("contoso-suite", "6.0", (EnvironmentFile.Shop, "2.0", []));
        _builds["7.0"] = _host.Hub.Server.AddBundle("contoso-suite", "7.0", (EnvironmentFile.Shop, "2.0", []));
        _builds["7.1"] = _host.Hub.Server.AddBundle("contoso-suite", "7.1", (EnvironmentFile.Shop, "9.0", []));
        _builds["7.1"]["isLatest"] = true;
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        await _output.DisposeAsync();
        await _error.DisposeAsync();
    }

    /// <summary>The one before it does not take its place, and what is inside keeps its own time.</summary>
    [Fact]
    public async Task TheNewestBuildEndsToo()
    {
        await RunWorkerAsync();

        Assert.Equal("Retired: bundles/contoso-suite/7.1\n1 retired, 0 not\n", await RetireAsync("bundles/contoso-suite/7.1"));
        await RunWorkerAsync();

        Assert.False(IsActive("7.1"));
        Assert.True(IsActive("7.0"));
        Assert.True(IsActive("newest shop"));
        Assert.Contains("prune", GetTags("7.1"));
        Assert.Equal("bundles/contoso-suite/7.1  (inactive, retired)\n", (await ShowAsync("bundles/contoso-suite/")).Split('\n')[2] + "\n");
        // It was the newest one until now, so the one before has a last day
        Assert.DoesNotContain("stays", await ShowAsync("bundles/contoso-suite/7.0"), StringComparison.Ordinal);
    }

    /// <summary>AC-015 of the specification.</summary>
    [Fact]
    public async Task WhatRunsIsRefused()
    {
        await LinkAsync(Test, "bundles/contoso-suite/7.0");

        await RefuseAsync($"Nothing was changed. bundles/contoso-suite/7.0 is still needed by {Test}. Use \"vardhall unlink\" for what does not run any more.\n", "bundles/contoso-suite/7.0");
        await RefuseAsync($"{Shop} is still needed by {Test}, bundles/contoso-suite/6.0, bundles/contoso-suite/7.0.", Shop);
        // One that can go does not go without the other
        await RefuseAsync("bundles/contoso-suite/7.0 is still needed by", "bundles/contoso-suite/6.0", "bundles/contoso-suite/7.0");
        await RunWorkerAsync();

        Assert.All(_builds.Keys, x => Assert.True(IsActive(x)));
    }

    /// <summary>An old bundle often has the same container as the one that runs.</summary>
    [Fact]
    public async Task ABundleThatOnlySharesAContainerCanGo()
    {
        await LinkAsync(Test, "bundles/contoso-suite/7.0");

        await RetireAsync("bundles/contoso-suite/6.0");
        await RunWorkerAsync();

        Assert.False(IsActive("6.0"));
        Assert.True(IsActive("shop"));
    }

    [Fact]
    public async Task WhatSaysWhatIsInsideStays()
    {
        await LinkAsync(Test, Shop);
        await RetireAsync("bundles/contoso-suite/6.0");

        // The last one that knows it
        await RefuseAsync($"bundles/contoso-suite/7.0 is still needed by {Test}.", "bundles/contoso-suite/7.0");
    }

    [Fact]
    public async Task EverythingTogetherCanGo()
    {
        await LinkAsync(Test, "bundles/contoso-suite/7.0");

        Assert.Equal($"Retired: {Test}\nRetired: bundles/contoso-suite/7.0\nRetired: bundles/contoso-suite/6.0\nRetired: {Shop}\n4 retired, 0 not\n", await RetireAsync(Test, "bundles/contoso-suite/7.0", "bundles/contoso-suite/6.0", Shop));
        await RunWorkerAsync();

        Assert.False(IsActive("7.0") || IsActive("6.0") || IsActive("shop"));
        // AC-022
        Assert.EndsWith("0 retired, 2 not\n", await RetireAsync(Test, Shop), StringComparison.Ordinal);
    }

    /// <summary>AC-011.</summary>
    [Fact]
    public async Task SharedContentStays()
    {
        await RunWorkerAsync();
        await RetireAsync("bundles/contoso-suite/6.0");
        await RunWorkerAsync();
        Assert.True(IsActive("shop"));
        await RetireAsync("bundles/contoso-suite/7.0");
        await RunWorkerAsync();

        // Its own time is not over
        Assert.True(IsActive("shop"));
        Assert.Contains("until", await ShowAsync(Shop), StringComparison.Ordinal);
    }

    /// <summary>AC-016.</summary>
    [Fact]
    public async Task AVersionLineEndsAndCanStartAgain()
    {
        foreach (var version in new[] { "1.4.0", "1.4.1", "1.4.2" })
        {
            _builds[version] = _host.Hub.AddBuild("APPLICATION", "cart", version, tags: "line:1.4");
        }

        _builds["1.5.0"] = _host.Hub.AddBuild("APPLICATION", "cart", "1.5.0", latest: true, tags: "line:1.5");

        await RefuseAsync("No build in applications/cart/ has the version line 9.", new RetireRequest { Paths = ["applications/cart/"], Line = "9" });
        Assert.EndsWith("3 retired, 0 not\n", await RunAsync(new RetireRequest { Paths = ["applications/cart/"], Line = "1.4" }), StringComparison.Ordinal);
        await RunWorkerAsync();
        Assert.Equal([false, false, false, true], (bool[])[IsActive("1.4.0"), IsActive("1.4.1"), IsActive("1.4.2"), IsActive("1.5.0")]);

        _builds["1.4.3"] = _host.Hub.AddBuild("APPLICATION", "cart", "1.4.3", tags: "line:1.4");
        await RunWorkerAsync();

        Assert.Equal([false, false, false, true], (bool[])[IsActive("1.4.0"), IsActive("1.4.1"), IsActive("1.4.2"), IsActive("1.4.3")]);
        Assert.Contains("stays", await ShowAsync("applications/cart/1.4.3"), StringComparison.Ordinal);
    }

    /// <summary>AC-017.</summary>
    [Fact]
    public async Task AFolderNeedsASecondWord()
    {
        await LinkAsync(Test, Shop);
        await LinkAsync("environments/contoso/live", Shop);

        Assert.Equal(LinkCommand.Failed, await RetireCommand.RunAsync(_host.CreateClient(), new RetireRequest { Paths = ["environments/contoso/"] }, _output, _error, Token));
        Assert.Equal($"Retired: environments/contoso/live\nRetired: {Test}\n", _output.ToString());
        Assert.Contains("--recursive", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains(Test, await ShowAsync("environments/"), StringComparison.Ordinal);

        Assert.Contains("this is a dry run", await RunAsync(new RetireRequest { Paths = ["environments/contoso/"], IsRecursive = true, IsDryRun = true }), StringComparison.Ordinal);
        Assert.Contains(Test, await ShowAsync("environments/"), StringComparison.Ordinal);

        Assert.EndsWith("2 retired, 0 not\n", await RunAsync(new RetireRequest { Paths = ["environments/contoso/"], IsRecursive = true }), StringComparison.Ordinal);
        Assert.EndsWith("0 retired, 1 not\n", await RunAsync(new RetireRequest { Paths = ["environments/contoso/"], IsRecursive = true }), StringComparison.Ordinal);
    }

    /// <summary>What is held is in the list too, before somebody adds the second word.</summary>
    [Fact]
    public async Task TheListOfAFolderNamesWhatIsHeld()
    {
        await LinkAsync(Test, "bundles/contoso-suite/7.0");

        Assert.Equal(LinkCommand.Failed, await RetireCommand.RunAsync(_host.CreateClient(), new RetireRequest { Paths = ["bundles/contoso-suite/"] }, _output, _error, Token));

        Assert.Equal("Retired: bundles/contoso-suite/6.0\nRetired: bundles/contoso-suite/7.1\n", _output.ToString());
        Assert.StartsWith($"Attention: bundles/contoso-suite/7.0: It is still needed by {Test}.\n", _error.ToString(), StringComparison.Ordinal);
    }

    /// <summary>AC-018.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARetirementCanBeTakenBack(bool isLinked)
    {
        await RunWorkerAsync();
        await RetireAsync("bundles/contoso-suite/6.0");
        await RunWorkerAsync();
        Assert.False(IsActive("6.0"));

        if (isLinked)
        {
            Assert.Equal(LinkCommand.Done, await LinkCommand.RunAsync(_host.CreateClient(), Test, ["bundles/contoso-suite/6.0"], null, null, false, _output, _error, Token));
            Assert.Contains("Not retired any more: bundles/contoso-suite/6.0\n", _output.ToString(), StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal("Back: bundles/contoso-suite/6.0\n1 back, 0 not\n", await RunAsync(new RetireRequest { Paths = ["bundles/contoso-suite/6.0"], IsUndo = true }));
            Assert.EndsWith("0 back, 1 not\n", await RunAsync(new RetireRequest { Paths = ["bundles/contoso-suite/6.0"], IsUndo = true }), StringComparison.Ordinal);
        }

        await RunWorkerAsync();
        Assert.True(IsActive("6.0"));
        Assert.DoesNotContain("prune", GetTags("6.0"));
        Assert.DoesNotContain("retired", await ShowAsync("bundles/contoso-suite/6.0"), StringComparison.Ordinal);
    }

    /// <summary>AC-009.</summary>
    [Fact]
    public async Task NeitherARenewalNorAnUploadBringsItBack()
    {
        var cart = _host.Hub.AddBuild("APPLICATION", "cart", "5");
        await RetireAsync("applications/cart/5");
        using var folder = new TemporaryFolder();
        folder.Write("cart.json", """{"bomFormat":"CycloneDX","specVersion":"1.6","version":1,"metadata":{"component":{"type":"application","name":"cart","version":"5"}},"components":[{"type":"library","name":"a","version":"1","purl":"pkg:npm/a@1"}]}""");

        Assert.Equal(LinkCommand.Failed, await RenewCommand.RunAsync(_host.CreateClient(), new RenewRequest { Paths = ["applications/cart/5"] }, _output, _error, Token));
        Assert.Contains("vardhall retire --undo applications/cart/5", _error.ToString(), StringComparison.Ordinal);
        Assert.NotEqual(0, await UploadAsync());
        Assert.Contains("cart:5: This version is retired, so it is not uploaded.", _error.ToString(), StringComparison.Ordinal);

        // Dependency-Track deleted it, so the version is free again
        _host.Hub.Server.Projects.Remove(cart);
        await UploadAsync();
        Assert.DoesNotContain("retired", _error.ToString(), StringComparison.Ordinal);
        _host.Hub.AddBuild("APPLICATION", "cart", "5");
        Assert.DoesNotContain("retired", await ShowAsync("applications/"), StringComparison.Ordinal);

        Task<int> UploadAsync()
        {
            _error.GetStringBuilder().Clear();
            return UploadCommand.RunAsync(_host.CreateClient(), new FileInfo(folder.GetPath("cart.json")), "cart", "5", false, null, [], (_, _) => Task.CompletedTask, _output, _error, Token);
        }
    }

    [Fact]
    public async Task AClusterGoesAfterItsEnvironments()
    {
        var old = _host.Hub.AddBuild("PLATFORM", "Cluster-1", "1.33");
        var cluster = _host.Hub.AddBuild("PLATFORM", "Cluster-1", "1.34", latest: true);
        (old["purl"], cluster["purl"]) = ("pkg:k8s/k8s.io%2Fkubernetes@1.33", "pkg:k8s/k8s.io%2Fkubernetes@1.34");
        await LinkAsync("clusters/cluster-1", Shop);
        await LinkAsync(Test, "clusters/cluster-1");
        await RunWorkerAsync();

        await RefuseAsync($"clusters/cluster-1 still has the environments {Test}.", "clusters/cluster-1");
        await RetireAsync(Test);
        await RetireAsync("clusters/cluster-1");
        await RunWorkerAsync();

        Assert.False(old["active"]!.GetValue<bool>());
        Assert.False(cluster["active"]!.GetValue<bool>());
        // Whoever reports it again wants to have it checked
        await LinkAsync("clusters/cluster-1", Shop);
        await RunWorkerAsync();
        Assert.True(cluster["active"]!.GetValue<bool>());
    }

    /// <summary>An earlier version kept it as a tag, and nobody reads that any more after the first round.</summary>
    [Fact]
    public async Task TheTagOfEarlierVersionsIsTakenOver()
    {
        var marked = _host.Hub.AddBuild("APPLICATION", "cart", "1", latest: true, tags: "Prune");
        var other = _host.Hub.AddBuild("APPLICATION", "agent", "1", latest: true, tags: "prune");
        // Two names that differ only in their case share one time, and nobody marked this one
        _host.Hub.AddBuild("APPLICATION", "Agent", "1");
        await RunWorkerAsync();
        await RunWorkerAsync();
        // The pages say it first, because nothing became inactive by the tag before
        Assert.True(marked["active"]!.GetValue<bool>());
        Assert.Contains("retired, until", await ShowAsync("applications/cart/1"), StringComparison.Ordinal);

        await PassHoursAsync(8 * 24);

        Assert.False(marked["active"]!.GetValue<bool>());
        Assert.True(other["active"]!.GetValue<bool>());
        await RunAsync(new RetireRequest { Paths = ["applications/cart/1"], IsUndo = true });
        await RunWorkerAsync();

        Assert.True(marked["active"]!.GetValue<bool>());
        Assert.Empty(marked["tags"]!.AsArray());
    }

    /// <summary>One that was inactive stays so, also in the newest bundle. A tag without an SBOM can be taken back too.</summary>
    [Fact]
    public async Task ATakenOverTagStaysWithAnInactiveBuild()
    {
        var cart = _host.Hub.AddBuild("APPLICATION", "cart", "1", active: false, tags: "prune");
        _host.Hub.Server.AddBundle("other-suite", "1", (EnvironmentFile.Shop, "9.0", [("cart", "1")]))["isLatest"] = true;
        var empty = _host.Hub.Server.Add("registry.example.com/empty", "1", true, false, ["prune"]);
        empty["classifier"] = "CONTAINER";
        for (var round = 0; round < 3; round++)
        {
            await RunWorkerAsync();
            _host.Time.Now = _host.Time.Now.AddHours(1);
        }

        Assert.False(cart["active"]!.GetValue<bool>());
        Assert.False(empty["active"]!.GetValue<bool>());
        Assert.Single(empty["tags"]!.AsArray());
        Assert.Contains("1 back", await RunAsync(new RetireRequest { Paths = ["containers/registry.example.com/empty/1"], IsUndo = true }), StringComparison.Ordinal);
    }

    /// <summary>The seven days start when nothing needs it any more.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATakenOverTagWaitsForWhatNeedsTheBuild(bool isNewest)
    {
        var old = _host.Hub.AddBuild("CONTAINER", "registry.example.com/web/old", "1", tags: "prune");
        _host.Hub.AddBuild("CONTAINER", "registry.example.com/web/old", "2", latest: true);
        var bundle = _host.Hub.Server.AddBundle("other-suite", "1", ("registry.example.com/web/old", "1", []));
        bundle["isLatest"] = isNewest;
        if (!isNewest)
        {
            _host.Hub.Server.AddBundle("other-suite", "2", ("registry.example.com/web/old", "2", []))["isLatest"] = true;
            await LinkAsync(Test, "bundles/other-suite/1");
        }

        await PassHoursAsync(9 * 24);
        Assert.True(old["active"]!.GetValue<bool>());

        if (isNewest)
        {
            bundle["isLatest"] = false;
            _host.Hub.Server.AddBundle("other-suite", "2", ("registry.example.com/web/old", "2", []))["isLatest"] = true;
        }
        else
        {
            await LinkAsync(Test, "bundles/other-suite/2");
        }

        // The bundle still counts by itself, and it is the last one that needs it
        await RetireAsync("bundles/other-suite/1");
        await PassHoursAsync(6 * 24);
        Assert.True(old["active"]!.GetValue<bool>());
        Assert.Contains("retired, until", await ShowAsync("containers/registry.example.com/web/old/1"), StringComparison.Ordinal);

        await PassHoursAsync(30);
        Assert.False(old["active"]!.GetValue<bool>());
    }

    /// <summary>Its place, its environments or its tag cannot be written. That has nothing to do with the others.</summary>
    [Fact]
    public async Task ARefusedTagDoesNotStopTheEnds()
    {
        await RunWorkerAsync();
        await LinkAsync(Test, Shop);
        await RetireAsync("bundles/contoso-suite/7.1");
        var id = _builds["shop"]["uuid"]!.GetValue<string>();
        _host.Hub.Override = x => (x.Method == HttpMethod.Patch) && x.RequestUri!.AbsolutePath.EndsWith(id, StringComparison.Ordinal) ? new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest) : null;

        await RunWorkerAsync();

        Assert.False(IsActive("7.1"));
    }

    /// <summary>Whoever uses the command does not want to wait for the seven days.</summary>
    [Fact]
    public async Task WhatATagRetiredCanEndAtOnce()
    {
        var cart = _host.Hub.AddBuild("APPLICATION", "cart", "1", latest: true, tags: "prune");
        await RunWorkerAsync();
        Assert.True(cart["active"]!.GetValue<bool>());

        Assert.Equal("Retired: applications/cart/1\n1 retired, 0 not\n", await RetireAsync("applications/cart/1"));
        await RunWorkerAsync();

        Assert.False(cart["active"]!.GetValue<bool>());
        Assert.EndsWith("0 retired, 1 not\n", await RetireAsync("applications/cart/1"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATakenOverTagOfAClusterWaitsForItsEnvironment()
    {
        var cluster = _host.Hub.AddBuild("PLATFORM", "cluster-1", "1.33", latest: true, tags: "prune");
        cluster["purl"] = "pkg:k8s/k8s.io%2Fkubernetes@1.33";
        // It was reported before the update. A report after it would take the retirement back
        var places = _host.Services.GetRequiredService<IPlaceStore>();
        var target = new LinkTarget(ItemKind.Cluster, "cluster-1", null);
        await places.TakeOverAsync([], true, Token);
        await places.ChangeAsync(ItemKind.Environment, "contoso/test", "cluster-1", x => PlaceEditor.Link(x, ItemKind.Environment, "contoso/test", [target], null, TimeSpan.FromDays(30), _host.Time.Now, "Key a"), [], "Key a", Token);
        await PassHoursAsync(9 * 24);
        Assert.True(cluster["active"]!.GetValue<bool>());
        await RetireAsync(Test);

        await PassHoursAsync(6 * 24);
        Assert.True(cluster["active"]!.GetValue<bool>());
        await PassHoursAsync(30);
        Assert.False(cluster["active"]!.GetValue<bool>());
    }

    /// <summary>It has no time of its own, and it is still there.</summary>
    [Fact]
    public async Task ATagWithoutAnSbomIsRememberedForever()
    {
        var empty = _host.Hub.Server.Add("registry.example.com/empty", "1", true, false, ["prune"]);
        empty["classifier"] = "CONTAINER";
        await RunWorkerAsync();
        _host.Time.Now = _host.Time.Now.AddDays(400);
        for (var round = 0; round < 3; round++)
        {
            await RunWorkerAsync();
            _host.Time.Now = _host.Time.Now.AddHours(1);
        }

        Assert.False(empty["active"]!.GetValue<bool>());
        Assert.Single(empty["tags"]!.AsArray());
    }

    private async Task PassHoursAsync(int hours)
    {
        for (var passed = 0; passed < hours; passed += 2)
        {
            _host.Time.Now = _host.Time.Now.AddHours(2);
            await RunWorkerAsync();
        }
    }

    /// <summary>Two different things can have the same name.</summary>
    [Fact]
    public async Task AClusterIsNotAnEnvironmentOfTheSameName()
    {
        await LinkAsync(Test, Shop);
        _host.Hub.AddBuild("PLATFORM", "contoso/test", "1.33", latest: true)["purl"] = "pkg:k8s/k8s.io%2Fkubernetes@1.33";

        Assert.Equal("Retired: clusters/contoso/test\n1 retired, 0 not\n", await RetireAsync("clusters/contoso/test"));

        Assert.Contains(Test, await ShowAsync("environments/"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AClusterWithAnEnvironmentIsRefusedAlsoWhenNobodyReportedIt()
    {
        var cluster = _host.Hub.AddBuild("PLATFORM", "Cluster-1", "1.33", latest: true);
        cluster["purl"] = "pkg:k8s/k8s.io%2Fkubernetes@1.33";
        await LinkAsync(Test, "clusters/cluster-1");

        await RefuseAsync($"clusters/cluster-1 still has the environments {Test}.", "clusters/cluster-1");
        Assert.EndsWith("2 retired, 0 not\n", await RetireAsync("clusters/cluster-1", Test), StringComparison.Ordinal);
    }

    /// <summary>They share one time, so both are checked and named.</summary>
    [Fact]
    public async Task NamesInAnotherCaseEndTogetherAndVersionsDoNot()
    {
        List<System.Text.Json.Nodes.JsonObject> carts = [_host.Hub.AddBuild("APPLICATION", "Cart", "1"), _host.Hub.AddBuild("APPLICATION", "cart", "1", latest: true)];
        List<System.Text.Json.Nodes.JsonObject> agents = [_host.Hub.AddBuild("APPLICATION", "agent", "1.0-RC"), _host.Hub.AddBuild("APPLICATION", "agent", "1.0-rc")];

        Assert.Equal("Retired: applications/Cart/1\nRetired: applications/cart/1\n2 retired, 0 not\n", await RetireAsync("applications/Cart/1"));
        Assert.Equal("Retired: applications/agent/1.0-RC\n1 retired, 0 not\n", await RetireAsync("applications/agent/1.0-RC"));
        Assert.EndsWith("1 retired, 1 not\n", await RetireAsync("applications/agent/1.0-RC", "applications/agent/1.0-rc"), StringComparison.Ordinal);
        await RunWorkerAsync();

        Assert.All(carts.Concat(agents), x => Assert.False(x["active"]!.GetValue<bool>()));
    }

    [Fact]
    public async Task ALineOfSeveralProductsNeedsASecondWord()
    {
        _host.Hub.AddBuild("APPLICATION", "agent", "1.4.1", tags: "line:1.4");
        _host.Hub.AddBuild("APPLICATION", "other", "1.4.9", tags: "line:1.4");
        var request = new RetireRequest { Paths = ["applications/"], Line = "1.4" };

        Assert.Equal(LinkCommand.Failed, await RetireCommand.RunAsync(_host.CreateClient(), request, _output, _error, Token));
        Assert.Contains("--recursive", _error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("retired", await ShowAsync("applications/"), StringComparison.Ordinal);
        Assert.EndsWith("2 retired, 0 not\n", await RunAsync(request with { IsRecursive = true }), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OneThatCannotEndDoesNotStopTheOthers()
    {
        await RunWorkerAsync();
        await RetireAsync("bundles/contoso-suite/6.0", "bundles/contoso-suite/7.1");
        var id = _builds["6.0"]["uuid"]!.GetValue<string>();
        _host.Hub.Override = x => (x.Method == HttpMethod.Patch) && x.RequestUri!.AbsolutePath.EndsWith(id, StringComparison.Ordinal) ? new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest) : null;

        await RunWorkerAsync();

        Assert.True(IsActive("6.0"));
        Assert.False(IsActive("7.1"));
    }

    /// <summary>Dependency-Track deletes it after some weeks, or does not show it for a moment.</summary>
    [Fact]
    public async Task ARetirementIsRememberedWithoutTheBuild()
    {
        var one = _host.Hub.AddBuild("APPLICATION", "agent", "1.4.1", tags: "line:1.4");
        var two = _host.Hub.AddBuild("APPLICATION", "agent", "1.4.2", latest: true, tags: "line:1.4");
        two["lastBomImport"] = one["lastBomImport"]!.GetValue<long>() + 1000;
        await RunWorkerAsync();
        await RetireAsync("applications/agent/1.4.2");
        await RunWorkerAsync();
        _host.Hub.Server.Projects.Remove(two);
        for (var round = 0; round < 3; round++)
        {
            _host.Time.Now = _host.Time.Now.AddHours(1);
            await RunWorkerAsync();
        }

        // It does not take the place of the one that is gone
        Assert.DoesNotContain("stays", await ShowAsync("applications/agent/1.4.1"), StringComparison.Ordinal);

        _host.Hub.Server.Projects.Add(two);
        await RunWorkerAsync();
        Assert.False(two["active"]!.GetValue<bool>());
        Assert.Contains("retired", await ShowAsync("applications/agent/1.4.2"), StringComparison.Ordinal);
    }

    /// <summary>A later bundle ships it again.</summary>
    [Fact]
    public async Task WhatTheNewestBundleHasInsideIsChecked()
    {
        var old = _host.Hub.AddBuild("CONTAINER", "registry.example.com/web/old", "1");
        _host.Hub.AddBuild("CONTAINER", "registry.example.com/web/old", "2", latest: true);
        await RetireAsync("containers/registry.example.com/web/old/1");
        await RunWorkerAsync();
        Assert.False(old["active"]!.GetValue<bool>());

        _host.Hub.Server.AddBundle("other-suite", "1", ("registry.example.com/web/old", "1", []))["isLatest"] = true;
        await RunWorkerAsync();

        Assert.True(old["active"]!.GetValue<bool>());
    }

    /// <summary>FM-003 of the specification.</summary>
    [Fact]
    public async Task NothingBecomesInactiveWhenSomethingElseStayedInactive()
    {
        await RunWorkerAsync();
        _builds["shop"]["active"] = false;
        await LinkAsync(Test, Shop);
        await RetireAsync("bundles/contoso-suite/7.1");
        var shop = _builds["shop"]["uuid"]!.GetValue<string>();
        _host.Hub.Override = x => (x.Method == HttpMethod.Patch) && x.RequestUri!.AbsolutePath.EndsWith(shop, StringComparison.Ordinal) ? new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden) : null;
        await RunWorkerAsync();
        Assert.True(IsActive("7.1"));

        _host.Hub.Override = _ => null;
        await RunWorkerAsync();
        Assert.True(IsActive("shop"));
        Assert.False(IsActive("7.1"));
    }

    [Theory]
    [InlineData("bundles/contoso-suite/9.9", null, false, "9.9")]
    [InlineData("bundles/contoso-suite/7.0", "26.2", false, "no version lines")]
    [InlineData("environments/contoso/", "26.2", false, "no version lines")]
    [InlineData("bundles/contoso-suite/", " ", false, "is empty")]
    [InlineData(Test, null, true, "cannot come back")]
    [InlineData("", null, false, "")]
    public async Task OneWrongPathChangesNothing(string path, string? line, bool isUndo, string reason)
    {
        await LinkAsync(Test, Shop);

        await RefuseAsync(reason, new RetireRequest { Paths = ["bundles/contoso-suite/6.0", path], Line = line, IsUndo = isUndo, IsRecursive = true });

        Assert.DoesNotContain("retired", await ShowAsync("bundles/contoso-suite/"), StringComparison.Ordinal);
    }

    private bool IsActive(string build) => _builds[build]["active"]!.GetValue<bool>();

    private IEnumerable<string> GetTags(string build) => _builds[build]["tags"]!.AsArray().Select(x => x!["name"]!.GetValue<string>());

    private Task RunWorkerAsync() => _host.Services.GetRequiredService<LinkWorker>().RunOnceAsync(Token);

    private async Task LinkAsync(string place, params string[] paths) =>
        Assert.True(await LinkCommand.RunAsync(_host.CreateClient(), place, paths, null, null, false, TextWriter.Null, _error, Token) != LinkCommand.Failed, _error.ToString());

    private Task<string> RetireAsync(params string[] paths) => RunAsync(new RetireRequest { Paths = paths });

    private async Task<string> RunAsync(RetireRequest request)
    {
        _output.GetStringBuilder().Clear();
        Assert.True(await RetireCommand.RunAsync(_host.CreateClient(), request, _output, _error, Token) == LinkCommand.Done, _error.ToString());
        return _output.ToString();
    }

    private Task RefuseAsync(string reason, params string[] paths) => RefuseAsync(reason, new RetireRequest { Paths = paths });

    private async Task RefuseAsync(string reason, RetireRequest request)
    {
        _error.GetStringBuilder().Clear();
        Assert.Equal(LinkCommand.Failed, await RetireCommand.RunAsync(_host.CreateClient(), request, TextWriter.Null, _error, Token));
        Assert.StartsWith("Nothing was changed. ", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains(reason, _error.ToString(), StringComparison.Ordinal);
        _error.GetStringBuilder().Clear();
    }

    private async Task<string> ShowAsync(string path)
    {
        using var output = new StringWriter { NewLine = "\n" };
        Assert.True(await ListCommand.RunAsync(_host.CreateClient(), path, false, output, _error, Token) == ListCommand.Done, _error.ToString());
        return output.ToString();
    }
}
