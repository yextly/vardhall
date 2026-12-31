using Microsoft.Extensions.DependencyInjection;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Tests;
using Yextly.Vardhall.Collector.Uploads;
using Yextly.Vardhall.Collector.Vulnerabilities;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Web.Client.Contracts;
using EnvironmentFile = Yextly.Vardhall.Collector.Tests.EnvironmentFile;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>Where a VM is, and what runs on it, through the commands and the hub.</summary>
public sealed class VmLinkTests : IAsyncLifetime
{
    private const string Test = "environments/contoso/test";
    private const string Shop = $"containers/{EnvironmentFile.Shop}/2.0";
    private const string Ingress = $"containers/{EnvironmentFile.Ingress}/4.2.0";

    private readonly TemporaryFolder _folder = new();
    private readonly StringWriter _output = new() { NewLine = "\n" };
    private readonly StringWriter _error = new() { NewLine = "\n" };
    private CommandHost _host = null!;

    private FakeHub Hub => _host.Hub;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await CommandHost.StartAsync();
        Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0", latest: true);
        Hub.AddBuild("CONTAINER", EnvironmentFile.Ingress, "4.2.0", latest: true);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        await _output.DisposeAsync();
        await _error.DisposeAsync();
        _folder.Dispose();
    }

    /// <summary>One call for each VM is enough, and none of them says anything about the others.</summary>
    [Fact]
    public async Task ANewVmReplacesNone()
    {
        await UploadAsync("web-01");
        await UploadAsync("web-02");

        await LinkAsync(Test, "vms/web-01");
        Assert.Equal("New: vms/WEB-02\nenvironments/contoso/test: 1 new, 0 not there any more, 0 as before\n", await LinkAsync(Test, "vms/WEB-02"));
        await LinkAsync("environments/contoso/live", "vms/web-01");

        Assert.Equal("environments/contoso/test\n  vms/web-01\n  vms/web-02\n", await ShowAsync(Test));
        Assert.Equal("vms/web-01\n  environments/contoso/live\n  environments/contoso/test\n", await ShowAsync("vms/web-01", holders: true));

        Assert.StartsWith("Not there any more: vms/WEB-02\n", await RunAsync(() => LinkCommand.RunUnlinkAsync(_host.CreateClient(), Test, ["vms/web-02"], false, _output, _error, Token)), StringComparison.Ordinal);
        Assert.Equal("environments/contoso/test\n  vms/web-01\n", await ShowAsync(Test));
    }

    [Fact]
    public async Task WhatRunsOnAVmRunsWhereTheVmIs()
    {
        await UploadAsync("web-01");
        await UploadAsync("node-01");
        await LinkAsync("vms/web-01", Shop);
        await LinkAsync("vms/node-01", Ingress);
        await LinkAsync("clusters/cluster-1", "vms/node-01");
        await LinkAsync(Test, "vms/web-01", "clusters/cluster-1");
        await LinkAsync("environments/contoso/live", "clusters/cluster-1");

        Assert.Equal($"{Test}\n  clusters/cluster-1  (no SBOM)\n    vms/node-01\n      {Ingress}\n  vms/web-01\n    {Shop}\n", await ShowAsync(Test));
        Assert.Equal($"{Shop}\n  vms/web-01\n    {Test}\n", await ShowAsync(Shop, holders: true));
        Assert.Equal($"{Ingress}\n  vms/node-01\n    clusters/cluster-1  (no SBOM)\n      environments/contoso/live\n      {Test}\n", await ShowAsync(Ingress, holders: true));

        // A package of the node itself
        var node = Find("node-01");
        Hub.Vulnerabilities["NVD/CVE-2026-1"] = ([], [node]);
        await RunAsync(() => AffectedCommand.RunAsync(_host.CreateClient(), "CVE-2026-1", _output, _error, Token));
        Assert.Contains("node-01: cluster-1, contoso/live, contoso/test, node-01", _output.ToString(), StringComparison.Ordinal);

        await _host.Services.GetRequiredService<LinkWorker>().RunOnceAsync(Token);
        Assert.Contains("env:contoso/live", node["tags"]!.AsArray().Select(x => x!["name"]!.GetValue<string>()));
    }

    /// <summary>A bundle can be spread over several servers.</summary>
    [Fact]
    public async Task ABundleOnSeveralVmsIsInTheirEnvironment()
    {
        Hub.Server.AddBundle("contoso-suite", "7.1", (EnvironmentFile.Shop, "2.0", []), (EnvironmentFile.Ingress, "4.2.0", []));
        await LinkAsync("vms/web-01", Shop);
        await LinkAsync("vms/web-02", Ingress);
        Assert.DoesNotContain("bundles/", await ShowAsync("vms/web-01"), StringComparison.Ordinal);
        await LinkAsync(Test, "vms/web-01", "vms/web-02");

        Assert.StartsWith($"{Test}\n  vms/web-01  (no SBOM)\n    {Shop}\n  vms/web-02  (no SBOM)\n    {Ingress}\n  bundles/contoso-suite/7.1\n", await ShowAsync(Test), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("vms/web-01", "vms/web-02", "vms/web-02 is a VM, and only an environment or a cluster can have VMs.")]
    [InlineData("vms/web-01", "clusters/cluster-1", "clusters/cluster-1 is a cluster, and only an environment can be on a cluster.")]
    [InlineData("vms/web-01", "environments/contoso/test", "nothing can run an environment")]
    [InlineData("vms/", Shop, "is not one environment or cluster")]
    [InlineData(Test, "vms/", "is a folder")]
    public async Task WhatCannotBeIsRefused(string place, string path, string expected)
    {
        await UploadAsync("web-02");

        Assert.Equal(LinkCommand.Failed, await LinkCommand.RunAsync(_host.CreateClient(), place, [path], null, null, false, _output, _error, Token));

        Assert.Contains(expected, _error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("environments/web-01", Shop, Test, "vms/web-01")]
    [InlineData("clusters/web-01", Shop, Test, "vms/web-01")]
    [InlineData("clusters/web-01", Shop, "vms/web-01", Ingress)]
    [InlineData(Test, "clusters/web-01", "clusters/cluster-1", "vms/web-01")]
    [InlineData(Test, "vms/web-01", "environments/web-01", Shop)]
    [InlineData("vms/web-01", Shop, "clusters/web-01", Ingress)]
    [InlineData("vms/web-01", Shop, Test, "clusters/web-01")]
    public async Task AVmNeverHasTheNameOfAPlaceAlsoWithoutAnSbom(string place, string path, string other, string otherPath)
    {
        await LinkAsync(place, path);

        Assert.Equal(LinkCommand.Failed, await LinkCommand.RunAsync(_host.CreateClient(), other, [otherPath], null, null, false, _output, _error, Token));

        Assert.Contains("cannot have the same name", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AListOfAVmSaysAllItsContainers()
    {
        _host.Time.Now = EnvironmentFile.Now;
        await LinkAsync("vms/web-01", Ingress);
        _host.Time.Now += TimeSpan.FromHours(1);
        var file = EnvironmentFile.Create("Web-01", null, (EnvironmentFile.Shop, "2.0"));
        file["metadata"]!["timestamp"] = "2026-01-31T22:30:00Z";
        var kind = file["metadata"]!["properties"]!.AsArray();
        kind[0]!["value"] = "vm";

        Assert.Equal($"New: {Shop}\nNot there any more: {Ingress}\nNot checked, no SBOM in the hub: vms/web-01\nvms/web-01: 1 new, 1 not there any more, 0 as before\n", await LinkFileAsync("vms/web-01", file));
        Assert.Contains("The file is for vms/Web-01, and not for clusters/web-01", await FailAsync("clusters/web-01"), StringComparison.Ordinal);

        kind.Add((JsonNode)EnvironmentFile.Property("vardhall:environment:cluster", "cluster-1"));
        Assert.Contains("only an environment can be on a cluster", await FailAsync("vms/web-01"), StringComparison.Ordinal);

        async Task<string> FailAsync(string place)
        {
            _folder.Write("list.json", file.ToJsonString());
            _error.GetStringBuilder().Clear();
            Assert.Equal(LinkCommand.Failed, await LinkCommand.RunAsync(_host.CreateClient(), place, [], new FileInfo(_folder.GetPath("list.json")), null, false, _output, _error, Token));
            return _error.ToString();
        }
    }

    [Fact]
    public async Task ALinkedVmWithoutAnSbomIsNotChecked()
    {
        Assert.StartsWith("New: vms/web-01\nNot checked, no SBOM in the hub: vms/web-01\n", await LinkAsync(Test, "vms/web-01"), StringComparison.Ordinal);

        Assert.Equal($"{Test}\n  vms/web-01  (no SBOM)\n", await ShowAsync(Test));
        Assert.Equal("vms/web-01  (no SBOM)\n", await ShowAsync("vms/"));
        var missing = Assert.Single(await GetMissingAsync());
        Assert.Equal((BuildKind.Vm, "web-01"), (missing.Build.Kind, missing.Build.Name));

        await UploadAsync("web-01");
        Assert.DoesNotContain("Not checked", await LinkAsync(Test, "vms/web-01"), StringComparison.Ordinal);
        Assert.Equal($"{Test}\n  vms/web-01\n", await ShowAsync(Test));
    }

    [Fact]
    public async Task AVmThatSomethingHasIsNotRetired()
    {
        await UploadAsync("web-01");
        await LinkAsync("vms/web-01", Shop);
        await LinkAsync(Test, "vms/web-01");
        await LinkAsync("clusters/cluster-1", "vms/web-01");

        Assert.Equal(LinkCommand.Failed, await RunRetireAsync(false, "vms/web-01"));
        Assert.Contains($"vms/web-01 is still in clusters/cluster-1, {Test}.", _error.ToString(), StringComparison.Ordinal);
        // The VM still has it
        Assert.Equal(LinkCommand.Failed, await RunRetireAsync(false, Shop));
        Assert.Contains("is still needed by vms/web-01", _error.ToString(), StringComparison.Ordinal);

        foreach (var place in new[] { Test, "clusters/cluster-1" })
        {
            Assert.Equal(LinkCommand.Done, await LinkCommand.RunUnlinkAsync(_host.CreateClient(), place, ["vms/web-01"], false, _output, _error, Token));
        }

        Assert.Equal("Retired: vms/web-01\n1 retired, 0 not\n", await RunAsync(() => RunRetireAsync(false, "vms/web-01")));
        await _host.Services.GetRequiredService<LinkWorker>().RunOnceAsync(Token);
        Assert.False(Find("web-01")["active"]!.GetValue<bool>());
        Assert.Equal("vms/web-01  (inactive, retired)\n", await ShowAsync("vms/web-01"));
        Assert.EndsWith("0 retired, 1 not\n", await RunAsync(() => RunRetireAsync(false, "vms/web-01")), StringComparison.Ordinal);

        // As for each other retired build
        Assert.Equal(UploadCommand.Failed, await RunUploadAsync("web-01"));
        Assert.Contains("vardhall retire --undo vms/web-01", _error.ToString(), StringComparison.Ordinal);
        _error.GetStringBuilder().Clear();
        Assert.Equal(LinkCommand.Failed, await RenewCommand.RunAsync(_host.CreateClient(), new RenewRequest { Paths = ["vms/web-01"] }, _output, _error, Token));
        Assert.Contains("It is retired.", _error.ToString(), StringComparison.Ordinal);

        Assert.Equal("Back: vms/web-01\n1 back, 0 not\n", await RunAsync(() => RunRetireAsync(true, "vms/web-01")));
        await UploadAsync("web-01");
        await RunAsync(() => RunRetireAsync(false, "vms/web-01"));
        Assert.Contains("Not retired any more: vms/web-01", await LinkAsync(Test, "vms/web-01"), StringComparison.Ordinal);
    }

    /// <summary>The links are from before Vardhall knew VMs, and nobody changes them.</summary>
    [Fact]
    public async Task AnOldLinkToADeviceFindsTheVm()
    {
        await AddOldLinksAsync(("contoso/test", "Router", "1.0"));
        var device = Hub.AddBuild("DEVICE", "router", "1.0", active: false);
        await _host.Services.GetRequiredService<LinkWorker>().RunOnceAsync(Token);

        // It is checked again, because it runs there
        Assert.True(device["active"]!.GetValue<bool>());
        Assert.Equal($"{Test}\n  vms/router\n", await ShowAsync(Test));
        Assert.Contains("until", await ShowAsync(Test, withTimes: true), StringComparison.Ordinal);
        Assert.Equal($"vms/router\n  {Test}\n", await ShowAsync("vms/router", holders: true));
        Assert.Empty(await GetMissingAsync());
        Assert.Equal(LinkCommand.Failed, await RunRetireAsync(false, "vms/router"));

        // The next SBOM is the VM, and Dependency-Track deletes the old entry some time later
        await UploadAsync("router");
        Assert.Equal($"{Test}\n  vms/router\n", await ShowAsync(Test));
        Hub.Server.Projects.Remove(device);
        Assert.Equal($"{Test}\n  vms/router\n", await ShowAsync(Test));

        // The old pipeline goes on, and its report counts
        var again = await LinkAsync(Test, "applications/router/1.0");
        Assert.Equal($"Counts as the VM vms/router: applications/router/1.0\n{Test}: 0 new, 0 not there any more, 1 as before\n", again);

        Assert.StartsWith("Not there any more: vms/router\n", await RunAsync(() => LinkCommand.RunUnlinkAsync(_host.CreateClient(), Test, ["vms/router"], false, _output, _error, Token)), StringComparison.Ordinal);
        Assert.Equal(LinkCommand.Done, await RunRetireAsync(false, "vms/router"));
    }

    /// <summary>Only the kind tells them apart, and a device is not in itself.</summary>
    [Fact]
    public async Task ADeviceCanHaveTheNameOfItsEnvironment()
    {
        await AddOldLinksAsync(("router", "router", "1.0"));
        Hub.AddBuild("DEVICE", "router", "1.0");

        await CheckAsync();
        await _host.Services.GetRequiredService<LinkWorker>().RunOnceAsync(Token);
        await CheckAsync();

        // Its reports go on
        Assert.EndsWith("environments/router: 0 new, 0 not there any more, 1 as before\n", await LinkAsync("environments/router", "applications/router/1.0"), StringComparison.Ordinal);

        async Task CheckAsync()
        {
            Assert.Equal("vms/router\n", await ShowAsync("vms/router"));
            Assert.Equal("environments/router\n  vms/router\n", await ShowAsync("environments/router"));
            Assert.DoesNotContain("vms/", await ShowAsync("environments/router", holders: true), StringComparison.Ordinal);
            Assert.Equal("vms/router\n  environments/router\n", await ShowAsync("vms/router", holders: true));
            var client = _host.CreateClient();
            Assert.Contains("there is nothing to renew", (await Assert.ThrowsAsync<HubException>(() => client.RenewAsync(new RenewRequest { Paths = ["vms/router"] }, Token))).Message, StringComparison.Ordinal);
            var renewed = Assert.Single((await client.RenewAsync(new RenewRequest { Paths = ["environments/router"] }, Token)).Renewed);
            Assert.Equal(("vms/router", "environments/router"), (renewed.Path, renewed.Place));
        }
    }

    /// <summary>Each environment has its own one, until the VM has an SBOM.</summary>
    [Fact]
    public async Task ALinkToOneVersionOfADeviceIsAboutThatOne()
    {
        await AddOldLinksAsync(("east", "router", "1.0"), ("west", "router", "1.1"), ("north", "router", "0.9"));
        Hub.Vulnerabilities["NVD/CVE-2026-1"] = ([], [Hub.AddBuild("DEVICE", "router", "1.0")]);
        Hub.AddBuild("DEVICE", "router", "1.1", latest: true, active: false);

        for (var i = 0; i < 2; i++)
        {
            Assert.Contains(": east\n", await FindAffectedAsync(), StringComparison.Ordinal);
            Assert.Equal($"environments/east\n  vms/router\nenvironments/west\n  vms/router{(i == 0 ? "  (inactive)" : "")}\n", await ShowAsync("environments/east") + await ShowAsync("environments/west"));
            await _host.Services.GetRequiredService<LinkWorker>().RunOnceAsync(Token);
            // The other one is checked again, because it runs too
            Assert.Equal([true, true], Hub.Server.Projects.Where(x => x["name"]!.GetValue<string>() == "router").Select(x => x["active"]!.GetValue<bool>()));
        }

        await UploadAsync("router");
        Assert.DoesNotContain("east", await FindAffectedAsync(), StringComparison.Ordinal);
        Assert.Equal("vms/router\n  environments/east\n  environments/west\n", await ShowAsync("vms/router", holders: true));

        async Task<string> FindAffectedAsync() => await RunAsync(() => AffectedCommand.RunAsync(_host.CreateClient(), "CVE-2026-1", _output, _error, Token));
    }

    /// <summary>Only the name is the same, and a missing SBOM must stay visible.</summary>
    [Fact]
    public async Task AnApplicationThatWasNeverUploadedStaysMissing()
    {
        await AddOldLinksAsync(("contoso/test", "router", "1.0"));
        await LinkAsync(Test, "applications/web-01/1.0");

        await UploadAsync("web-01");
        await UploadAsync("router");
        await _host.Services.GetRequiredService<LinkWorker>().RunOnceAsync(Token);

        Assert.Equal($"{Test}\n  applications/router/1.0  (no SBOM)\n  applications/web-01/1.0  (no SBOM)\n", await ShowAsync(Test));
        Assert.Equal([(BuildKind.Application, "router"), (BuildKind.Application, "web-01")], (await GetMissingAsync()).Select(x => (x.Build.Kind, x.Build.Name)));
    }

    [Fact]
    public async Task AnOldLinkIsChangedOnceAndWrittenDown()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        var key = (await administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest("tests", KeyPurpose.Mark, new DateOnly(2026, 6, 1)))).Key;
        var device = host.Hub.AddBuild("DEVICE", "router", "1.0");
        host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0", latest: true);
        Task<LinkResult> SendAsync(string place, string path) => new VardhallClient(host.Client, host.Client.BaseAddress!, key).LinkAsync(new LinkRequest { Place = place, Paths = [path] }, isLinking: true, Token);
        await SendAsync("environments/east", Shop);
        await SendAsync("environments/west", Shop);
        await host.Database.ReadAsync<int>("""
            INSERT INTO links ("Id", "PlaceId", "Kind", "Name", "Version", "RenewedAt", "RenewedBy", "EndsAt") SELECT gen_random_uuid(), "Id", 'Application', 'Router', '1.0', '2026-01-01', 'Key a', '2026-03-01' FROM places;
            SELECT 1
            """);

        // What was there is changed before a call for another place, and by all of them at once
        await Task.WhenAll(Enumerable.Range(1, 6).Select(x => SendAsync($"environments/test-{x}", Shop)));

        Assert.Equal("Vm router 1.0 Key a, Vm router 1.0 Key a", await host.Database.ReadAsync<string>("SELECT string_agg(concat_ws(' ', \"Kind\", \"Name\", \"Version\", \"RenewedBy\"), ', ') FROM links WHERE upper(\"Name\") = 'ROUTER' AND \"EndsAt\" = '2026-03-01'"));
        Assert.Equal(2L, await host.Database.ReadAsync<long>("SELECT count(*) FROM links WHERE upper(\"Name\") = 'ROUTER'"));
        Assert.Equal(
            "environments/east: applications/Router/1.0\nenvironments/west: applications/Router/1.0 > environments/east: vms/router\nenvironments/west: vms/router",
            await host.Database.ReadAsync<string>("SELECT string_agg(\"Before\" || ' > ' || \"After\", ' and ') FROM audit_entries WHERE \"Before\" LIKE '%Router%'"));

        // The old pipeline still works after Dependency-Track deleted the device, and says nothing about another place
        host.Hub.Server.Projects.Remove(device);
        Assert.Equal(["vms/router"], (await SendAsync("environments/east", "applications/router/1.0")).Kept);
        Assert.Equal(["applications/router/1.0"], (await SendAsync("environments/test-1", "applications/router/1.0")).NotChecked);
    }

    [Fact]
    public async Task ABundleOnANodeIsShownOnce()
    {
        Hub.Server.AddBundle("contoso-suite", "7.1", (EnvironmentFile.Shop, "2.0", []));
        await LinkAsync("vms/node-01", Shop);
        await LinkAsync("clusters/cluster-1", "vms/node-01");
        await LinkAsync(Test, "clusters/cluster-1");

        Assert.Equal($"{Test}\n  clusters/cluster-1  (no SBOM)\n    vms/node-01  (no SBOM)\n      bundles/contoso-suite/7.1\n        {Shop}\n", await ShowAsync(Test));
        Assert.Equal($"bundles/contoso-suite/7.1\n  vms/node-01  (no SBOM)\n    clusters/cluster-1  (no SBOM)\n      {Test}\n", await ShowAsync("bundles/contoso-suite/7.1", holders: true));
    }

    /// <summary>Another version of it is there, so somebody means the application.</summary>
    [Fact]
    public async Task AnApplicationWithTheNameOfAVmStaysOne()
    {
        await UploadAsync("web-01");
        Hub.AddBuild("APPLICATION", "web-01", "1.0", latest: true);

        Assert.Contains("Not checked, no SBOM in the hub: applications/web-01/2.0", await LinkAsync(Test, "applications/web-01/2.0"), StringComparison.Ordinal);
        await LinkAsync(Test, "applications/web-01/1.0");

        Assert.Equal($"{Test}\n  applications/web-01/1.0\n  applications/web-01/2.0  (no SBOM)\n", await ShowAsync(Test));
    }

    [Fact]
    public async Task RenewingAVmIsAboutItsSbomAndWhatRunsOnIt()
    {
        await UploadAsync("web-01");
        await LinkAsync("vms/web-01", Shop);

        var result = await _host.CreateClient().RenewAsync(new RenewRequest { Paths = ["vms/web-01"], Days = 100 }, Token);

        Assert.Equal([(Shop, "vms/web-01"), ("vms/web-01", null)], result.Renewed.Select(x => (x.Path, x.Place)));
        Assert.All(result.Renewed, x => Assert.Equal(_host.Time.Now.AddDays(100), x.Until, TimeSpan.FromMinutes(1)));

        // A device from before has no time of its own
        Hub.AddBuild("DEVICE", "camera", "1");
        Assert.Contains("nothing to renew", (await Assert.ThrowsAsync<HubException>(() => _host.CreateClient().RenewAsync(new RenewRequest { Paths = ["vms/camera"] }, Token))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallsForDifferentPlacesAtOnceAllCount()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        var key = (await administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest("tests", KeyPurpose.Mark, new DateOnly(2026, 6, 1)))).Key;
        host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0", latest: true);
        Task<LinkResult> SendAsync(string place, string path) => new VardhallClient(host.Client, host.Client.BaseAddress!, key).LinkAsync(new LinkRequest { Place = place, Paths = [path] }, isLinking: true, Token);

        // One call for each VM, and each VM says itself what runs on it
        await Task.WhenAll(Enumerable.Range(1, 8).SelectMany(x => new[] { SendAsync("environments/test", $"vms/web-0{x}"), SendAsync("environments/live", $"vms/web-0{x}"), SendAsync($"vms/web-0{x}", Shop) }));

        Assert.Equal(16L, await host.Database.ReadAsync<long>("SELECT count(*) FROM links WHERE \"Kind\" = 'Vm'"));
        Assert.Equal(8L, await host.Database.ReadAsync<long>("SELECT count(*) FROM places WHERE \"Kind\" = 'Vm'"));

        // One name is not two things, whoever comes first
        for (var i = 0; i < 5; i++)
        {
            var (vm, name) = ($"vms/db-0{i}", $"environments/db-0{i}");
            var outcomes = await Task.WhenAll(new[] { SendAsync("environments/test", vm), SendAsync(name, Shop) }.Select(async x => await Record.ExceptionAsync(() => x)));
            Assert.Contains("cannot have the same name", Assert.Single(outcomes.OfType<HubException>()).Message, StringComparison.Ordinal);
        }
    }

    /// <summary>As the version before this one saved them, when a device was an application.</summary>
    private Task AddOldLinksAsync(params (string Environment, string Name, string Version)[] links) =>
        _host.Services.GetRequiredService<IPlaceStore>().TakeOverAsync(
            [.. links.Select(x => new Place
            {
                Kind = ItemKind.Environment,
                Name = x.Environment,
                IsKindKnown = true,
                Links = [new PlaceLink { Target = new LinkTarget(ItemKind.Application, x.Name, x.Version), DataFrom = _host.Time.Now, RenewedAt = _host.Time.Now, RenewedBy = "tests", EndsAt = _host.Time.Now.AddDays(30) }],
            })],
            hasBuilds: true,
            Token);

    private async Task<IReadOnlyList<MissingBuild>> GetMissingAsync() =>
        (await _host.Client.GetFromJsonAsync<Answer<EnvironmentDetail>>("api/environment?name=contoso/test", new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } }, Token))!.Content.Missing;

    private JsonObject Find(string name) => Hub.Server.Projects.Single(x => x["name"]!.GetValue<string>() == name);

    private async Task UploadAsync(string name) => Assert.True(await RunUploadAsync(name) == UploadCommand.Done, _error.ToString());

    private Task<int> RunUploadAsync(string name)
    {
        _folder.Write("sbom.json", VmFile.Create());
        return UploadCommand.RunAsync(_host.CreateClient(), new FileInfo(_folder.GetPath("sbom.json")), name, null, false, null, [], (_, _) => Task.CompletedTask, _output, _error, Token, isVm: true);
    }

    private Task<string> LinkAsync(string place, params string[] paths) => RunAsync(() => LinkCommand.RunAsync(_host.CreateClient(), place, paths, null, null, false, _output, _error, Token));

    private Task<string> LinkFileAsync(string place, JsonObject file)
    {
        _folder.Write("list.json", file.ToJsonString());
        return RunAsync(() => LinkCommand.RunAsync(_host.CreateClient(), place, [], new FileInfo(_folder.GetPath("list.json")), null, false, _output, _error, Token));
    }

    private Task<int> RunRetireAsync(bool isUndo, string path)
    {
        _error.GetStringBuilder().Clear();
        return RetireCommand.RunAsync(_host.CreateClient(), new RetireRequest { Paths = [path], IsUndo = isUndo }, _output, _error, Token);
    }

    // What it wrote, unless it failed
    private async Task<string> RunAsync(Func<Task<int>> run)
    {
        _output.GetStringBuilder().Clear();
        Assert.True(await run() != LinkCommand.Failed, _error.ToString());
        return _output.ToString();
    }

    private async Task<string> ShowAsync(string path, bool holders = false, bool withTimes = false)
    {
        var text = await RunAsync(() => ListCommand.RunAsync(_host.CreateClient(), path, holders, _output, _error, Token));
        return withTimes ? text : TreeText.RemoveTimes(text);
    }
}
