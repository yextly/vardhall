using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Yextly.Vardhall.Collector.Tests;
using Yextly.Vardhall.Collector.Uploads;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What the pages get about VMs, and where VMs could be taken for something else.</summary>
public sealed class VmViewTests : IAsyncLifetime
{
    private const string Test = "environments/contoso/test";
    private const string Live = "environments/contoso/live";
    private const string Shop = "containers/registry.example.com/shop/2.0";
    private const string OpenSsl = "pkg:deb/ubuntu/openssl@3.0.13-0ubuntu3";

    private readonly SupportPlugin _dates = new();
    private readonly TemporaryFolder _folder = new();
    private readonly StringWriter _output = new();
    private CommandHost _host = null!;

    private FakeHub Hub => _host.Hub;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _dates.Add("ubuntu", null, ("24.04", "2029-05-31"), ("20.04", "2025-05-31"));
        await _dates.StartAsync();
        _host = await CommandHost.StartAsync(_dates.Address);
        _host.Time.Now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        await _dates.DisposeAsync();
        await _output.DisposeAsync();
        _folder.Dispose();
    }

    [Fact]
    public async Task TheListHasWhatWasUploadedAndWhatWasOnlyLinked()
    {
        var old = await UploadAsync("web-01", release: "20.04");
        await UploadAsync("web-02");
        Hub.AddFinding(old, Hub.AddComponent(old, "openssl", "3.0.13-0ubuntu3", OpenSsl), "CVE-2026-1", isExploited: true);
        Hub.AddFinding(old, Hub.AddComponent(old, "curl", "8.5", "pkg:deb/ubuntu/curl@8.5"), "CVE-2026-2", severity: "LOW");
        await LinkAsync(Test, "vms/web-01", "vms/web-03");
        old["lastVulnerabilityAnalysis"] = 1_767_225_700_000;

        var vms = await GetVmsAsync();

        Assert.Equal(["web-01", "web-02", "web-03"], vms.Select(x => x.Build.Name));
        Assert.Equal((new VmSystem("ubuntu", "20.04", SupportState.Ended, new DateOnly(2025, 5, 31)), 1), (vms[0].System, vms[0].Urgent));
        // Nothing looked for vulnerabilities in it yet, and that is not zero
        Assert.Equal((SupportState.Supported, null, 0), (vms[1].System!.State, vms[1].Urgent, vms[1].Environments.Count));
        Assert.Equal(["contoso/test"], vms[0].Environments);
        Assert.Equal(DateTimeOffset.Parse(VmFile.Time, null), vms[0].SbomFrom);

        // Nothing about it looks like an answer
        Assert.Equal((null, null, null, null), (vms[2].Build.Id, vms[2].System, vms[2].Urgent, vms[2].SbomFrom));
        Assert.Equal(["contoso/test"], vms[2].Environments);
    }

    [Theory]
    [InlineData("24.04", SupportState.Supported)]
    [InlineData("30.04", SupportState.NotKnown)]
    [InlineData("", SupportState.NotKnown)]
    public async Task AnOperatingSystemIsOnlySupportedWhenTheDatesSayIt(string release, SupportState expected)
    {
        await UploadAsync("web-01", release: release);

        var system = Assert.Single(await GetVmsAsync()).System!;

        Assert.Equal(("ubuntu", release, expected), (system.Name, system.Version, system.State));
    }

    [Fact]
    public async Task TheOperatingSystemIsKnownWithoutSupportDates()
    {
        await using var host = await CommandHost.StartAsync();
        var vm = host.Hub.AddBuild("DEVICE", "web-01", "(vm)");
        host.Hub.AddComponent(vm, "ubuntu", "24.04", null)["classifier"] = "OPERATING_SYSTEM";

        Assert.Equal(new VmSystem("ubuntu", "24.04", SupportState.NotKnown, null), Assert.Single(await GetVmsAsync(host)).System);
        Assert.Equal("24.04", (await GetAsync<BuildDetail>($"builds/{vm["uuid"]}", host)).Vm!.System!.Version);
    }

    /// <summary>A link that somebody repeats keeps a VM active, also when its server stopped to upload.</summary>
    [Fact]
    public async Task AnOldSbomIsMarkedAlsoWhenItWasUploadedToday()
    {
        _host.Time.Now += TimeSpan.FromDays(31);
        var vm = await UploadAsync("web-01");
        await UploadAsync("web-02", time: "2026-02-01T10:00:00Z");
        await LinkAsync(Test, "vms/web-01", "vms/web-02");

        Assert.Equal([true, false], (await GetVmsAsync()).Select(x => x.IsOld));
        Assert.Equal([true, false], (await GetAsync<EnvironmentDetail>("environment?name=contoso/test")).Vms.Select(x => x.IsOld));
        Assert.True((await GetAsync<BuildDetail>($"builds/{vm["uuid"]}")).Vm!.IsOld);
        var overview = await GetAsync<Overview>("overview");
        Assert.Equal((2, 1), (overview.Vms, overview.Environments));
        Assert.Equal(["web-01"], overview.OldVms);
    }

    /// <summary>Dependency-Track can take an SBOM and then not import it. Then the packages are still those of the last import.</summary>
    [Fact]
    public async Task AnSbomThatWasNeverImportedDoesNotMakeAVmNewer()
    {
        var vm = await UploadAsync("web-01");
        var imported = _host.Time.Now;
        _host.Time.Now += TimeSpan.FromDays(31);
        await UploadAsync("web-01", time: "2026-02-01T10:00:00Z", isImported: false);
        await LinkAsync(Test, "vms/web-01");

        var summary = Assert.Single(await GetVmsAsync());
        Assert.Equal((true, imported), (summary.IsOld, summary.SbomFrom));
        Assert.True(Assert.Single((await GetAsync<EnvironmentDetail>("environment?name=contoso/test")).Vms).IsOld);
        var detail = (await GetAsync<BuildDetail>($"builds/{vm["uuid"]}")).Vm!;
        Assert.Equal((true, imported), (detail.IsOld, detail.SbomFrom));
        Assert.Equal(["web-01"], (await GetAsync<Overview>("overview")).OldVms);
    }

    /// <summary>The import comes later than the upload, and the clocks of the servers are not the same.</summary>
    [Theory]
    [InlineData(-29 * 24 * 60)]
    [InlineData(-50)]
    [InlineData(1)]
    public async Task ANewSbomIsNotOldWhateverTheTimeOfItsImport(int minutes)
    {
        await UploadAsync("web-01", time: "2026-01-01T11:59:00Z");
        Hub.Server.Projects.Single()["lastBomImport"] = _host.Time.Now.AddMinutes(minutes).ToUnixTimeMilliseconds();
        await LinkAsync(Test, "vms/web-01");

        Assert.False(Assert.Single(await GetVmsAsync()).IsOld);
        Assert.Empty((await GetAsync<Overview>("overview")).OldVms);
    }

    [Fact]
    public async Task OldSupportDatesAreNamedWhereAVmIsShown()
    {
        await UploadAsync("web-01");
        await LinkAsync(Test, "vms/web-01");
        await GetVmsAsync();
        Assert.Empty(await GetProblemsAsync<IReadOnlyList<VmSummary>>("vms"));

        _dates.IsFailing = true;
        _host.Time.Now += TimeSpan.FromDays(40);
        // The first page after a break gets the last answers
        while ((await GetProblemsAsync<IReadOnlyList<VmSummary>>("vms")).Count == 0)
        {
            await Task.Delay(50, Token);
            _host.Time.Now += TimeSpan.FromMinutes(6);
        }

        Assert.Equal(SupportState.Supported, Assert.Single(await GetVmsAsync()).System!.State);
        Assert.Contains(await GetProblemsAsync<IReadOnlyList<VmSummary>>("vms"), x => x.Contains("support dates", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(await GetProblemsAsync<EnvironmentDetail>("environment?name=contoso/test"), x => x.Contains("support dates", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ARetiredVmBringsNoProblemsOfOtherBuilds()
    {
        var vm = await UploadAsync("web-01");
        vm["active"] = false;
        await LinkAsync(Test, Shop);

        Assert.Null(Assert.Single(await GetAsync<IReadOnlyList<VmSummary>>("vms")).System);
        Assert.Empty(await GetProblemsAsync<IReadOnlyList<VmSummary>>("vms"));
    }

    [Theory]
    [InlineData(true, "The content of web-01 could not be read")]
    [InlineData(false, "The content of 1 build is still being read")]
    public async Task OnlyWhatIsMissingAboutTheVmsIsNamed(bool isFailing, string expected)
    {
        var vm = await UploadAsync("web-01");
        var shop = Hub.AddBuild("CONTAINER", "registry.example.com/shop", "3.0", latest: true);
        var gate = new TaskCompletionSource();
        Hub.Slow = isFailing ? null : ($"/component/project/{vm["uuid"]}", gate.Task);
        Hub.Override = x => isFailing && new[] { vm, shop }.Any(b => x.RequestUri!.AbsolutePath.EndsWith($"/component/project/{b["uuid"]}", StringComparison.Ordinal)) ? FakeHub.Refuse(System.Net.HttpStatusCode.Forbidden) : null;
        await LinkAsync(Test, Shop, "vms/web-01");

        Assert.StartsWith(expected, Assert.Single(await GetProblemsAsync<IReadOnlyList<VmSummary>>("vms")), StringComparison.Ordinal);
        Assert.StartsWith(expected, Assert.Single(await GetProblemsAsync<EnvironmentDetail>("environment?name=contoso/test")), StringComparison.Ordinal);
        gate.SetResult();
    }

    [Fact]
    public async Task TheOverviewDoesNotCountARetiredVm()
    {
        (await UploadAsync("web-01"))["active"] = false;
        (await UploadAsync("web-02"))["active"] = false;
        await UploadAsync("web-03");
        await LinkAsync(Test, "vms/web-02", "vms/web-04");

        Assert.Equal(3, (await GetAsync<Overview>("overview")).Vms);
        Assert.Equal(["web-01", "web-02", "web-03", "web-04"], (await GetAsync<IReadOnlyList<VmSummary>>("vms")).Select(x => x.Build.Name));
    }

    [Fact]
    public async Task AVmInAnEnvironmentIsNoOtherEnvironment()
    {
        var shop = Hub.AddBuild("CONTAINER", "registry.example.com/shop", "2.0", latest: true);
        var vm = await UploadAsync("web-01");
        await UploadAsync("node-01");
        await UploadAsync("db-01");
        foreach (var build in new[] { shop, vm })
        {
            Hub.AddFinding(build, Hub.AddComponent(build, "openssl", "3.0.13-0ubuntu3", OpenSsl), "CVE-2026-1");
        }

        await LinkAsync("vms/web-01", Shop);
        await LinkAsync("vms/node-01", Shop);
        await LinkAsync("clusters/cluster-1", "vms/node-01");
        await LinkAsync(Test, "vms/web-01");
        await LinkAsync(Live, "clusters/cluster-1");

        // As before, a cluster has an entry
        string[] places = ["cluster-1", "contoso/live", "contoso/test"];
        var environments = await GetAsync<IReadOnlyList<EnvironmentSummary>>("environments");
        Assert.Equal(places, environments.Select(x => x.Name));
        Assert.All(environments, x => Assert.Equal((1, 1, false), (x.Vms, x.Containers, x.IsVm)));
        Assert.Equal(3, (await GetAsync<Overview>("overview")).Environments);
        Assert.Equal(3, Assert.Single((await GetAsync<ProductList>("products")).Containers).Environments);
        Assert.Equal(places, (await GetAsync<BuildDetail>($"builds/{shop["uuid"]}")).Environments);

        var finding = await GetAsync<FindingDetail>($"vulnerability?vulnerability=CVE-2026-1&component={Uri.EscapeDataString(OpenSsl)}");
        Assert.Equal((3, 3), (finding.Summary.Environments, finding.Usage.Count));
        Assert.Equal("web-01", Assert.Single(finding.Vms).Name);
        Assert.Equal(["web-01"], finding.Usage.Single(x => x.Environment == "contoso/test").Applications.Select(x => x.Name));
        Assert.True(Assert.Single(finding.Summary.Products, x => x.Name == "web-01").IsVm);
        Assert.Empty(finding.Applications);

        // Without any other place, its name is the only one that says where the container runs
        await LinkAsync("vms/db-01", Shop);
        // The pages keep a reading for some minutes
        _host.Time.Now += TimeSpan.FromMinutes(6);
        Assert.Equal((true, 1), (await GetAsync<IReadOnlyList<EnvironmentSummary>>("environments")).Where(x => x.Name == "db-01").Select(x => (x.IsVm, x.Containers)).Single());
        Assert.Contains("db-01", (await GetAsync<BuildDetail>($"builds/{shop["uuid"]}")).Environments);
        Assert.Empty((await GetVmsAsync()).Single(x => x.Build.Name == "db-01").Environments);
    }

    [Fact]
    public async Task ThePageOfAVmHasWhatRunsOnIt()
    {
        var shop = Hub.AddBuild("CONTAINER", "registry.example.com/shop", "2.0", latest: true);
        Hub.AddFinding(shop, Hub.AddComponent(shop, "openssl", "3.0.13-0ubuntu3", OpenSsl), "CVE-2026-1");
        var vm = await UploadAsync("web-01");
        await LinkAsync("vms/web-01", Shop, "containers/registry.example.com/mail/1.0");
        await LinkAsync(Test, "vms/web-01");

        var build = await GetAsync<BuildDetail>($"builds/{vm["uuid"]}");

        Assert.Equal(("ubuntu", null, false), (build.Vm!.System!.Name, build.Vm.ComponentsBefore, build.Vm.IsOld));
        Assert.Equal(["contoso/test"], build.Environments);
        Assert.Equal((1, "2.0"), Assert.Single(build.Vm.Containers.Select(x => (x.Findings, x.Build.Version))));
        Assert.Equal("registry.example.com/mail", Assert.Single(build.Vm.Missing).Build.Name);
        Assert.Equal(["contoso/test"], build.Vm.Missing[0].Environments);
        Assert.Equal(2, build.Vm.Reports!.Count);
        Assert.All(build.Vm.Reports, x => Assert.Equal(("web-01", FakeHub.GetId(vm)), (x.Place, x.Vm!.Id)));
        Assert.Null(build.Comparison);
        Assert.Null((await GetAsync<BuildDetail>($"builds/{shop["uuid"]}")).Vm);
    }

    [Fact]
    public async Task AMuchShorterSbomIsOnThePageOfTheVm()
    {
        await UploadAsync("web-01", packages: ["a", "b", "c", "d", "e", "f"]);
        var vm = await UploadAsync("web-01", time: "2026-01-01T11:00:00Z", packages: "a");

        var build = await GetAsync<BuildDetail>($"builds/{vm["uuid"]}");

        // The operating system is a component too
        Assert.Equal((7, 2), (build.Vm!.ComponentsBefore, build.Vm.Components));
    }

    /// <summary>It sent its packages, so it runs, whatever somebody linked.</summary>
    [Fact]
    public async Task AVmIsInUseWithoutAnEnvironment()
    {
        var vm = await UploadAsync("web-01", release: "20.04");
        Hub.AddFinding(vm, Hub.AddComponent(vm, "openssl", "3.0.13-0ubuntu3", OpenSsl), "CVE-2026-1", isExploited: true);
        Hub.Vulnerabilities["NVD/CVE-2026-1"] = ([], [vm]);
        vm["lastVulnerabilityAnalysis"] = _host.Time.Now.ToUnixTimeMilliseconds();
        await GetVmsAsync();

        var overview = await GetAsync<Overview>("overview");
        Assert.Equal((1, 1, 1, 0), (overview.UrgentInUse, overview.FindingsInUse, overview.BuildsInUse, overview.Environments));
        Assert.Equal((FindingUse.InUse, 0), Assert.Single((await GetAsync<FindingList>("vulnerabilities?use=InUse")).Items.Select(x => (x.Use, x.Environments))));
        Assert.Empty((await GetAsync<FindingList>("vulnerabilities?use=Newest")).Items);
        Assert.Equal(1, Assert.Single((await GetAsync<FindingList>("vulnerabilities?use=InUse&byComponent=true")).Components!).Vulnerabilities);
        Assert.Equal("ubuntu", Assert.Single((await GetAsync<SupportList>("support?use=InUse&toFix=true")).Items).Product);
        Assert.Equal((1, 0, 1), Assert.Single((await GetAsync<ProductList>("products")).Vms.Select(x => (x.VersionsInUse, x.Environments, x.FindingsInUse))));

        // No environment appears that nobody named
        Assert.Empty(await GetAsync<IReadOnlyList<EnvironmentSummary>>("environments"));
        Assert.Empty((await GetAsync<BuildDetail>($"builds/{vm["uuid"]}")).Environments);
        Assert.Empty(Assert.Single(await GetVmsAsync()).Environments);
        var version = Assert.Single(Assert.Single((await GetAsync<SearchResult>("search?q=openssl")).Components).Versions);
        Assert.Equal((0, "web-01"), (version.Usage.Count, Assert.Single(version.Unused).Name));
        Assert.Equal("web-01", Assert.Single((await GetAsync<SearchResult>("search?q=CVE-2026-1")).Vulnerability!.Unused).Name);
    }

    [Fact]
    public async Task AVmThatNobodyLookedAtLeavesTheNumbersInUseOpen()
    {
        await UploadAsync("web-01");

        Assert.Null((await GetAsync<Overview>("overview")).UrgentInUse);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AVmThatIsNotActiveIsNotInUseByItself(bool runsSomething)
    {
        var shop = Hub.AddBuild("CONTAINER", "registry.example.com/shop", "2.0", latest: true);
        var vm = await UploadAsync("web-01");
        Hub.AddFinding(vm, Hub.AddComponent(vm, "openssl", "3.0.13-0ubuntu3", OpenSsl), "CVE-2026-1");
        Hub.AddFinding(shop, Hub.AddComponent(shop, "curl", "8.5", "pkg:deb/ubuntu/curl@8.5"), "CVE-2026-2");
        if (runsSomething)
        {
            await LinkAsync("vms/web-01", Shop);
        }

        vm["active"] = false;
        _host.Time.Now += TimeSpan.FromMinutes(6);

        Assert.Equal(runsSomething ? 1 : 0, (await GetAsync<Overview>("overview")).BuildsInUse);
        Assert.Equal(runsSomething ? ["CVE-2026-2"] : [], (await GetAsync<FindingList>("vulnerabilities?use=InUse")).Items.Select(x => x.Vulnerability));
    }

    [Fact]
    public async Task ALinkedVmWithoutAnSbomIsNotCheckedInTheEnvironment()
    {
        await LinkAsync(Test, "vms/web-01");

        var environment = await GetAsync<EnvironmentDetail>("environment?name=contoso/test");

        Assert.Equal((null, null), Assert.Single(environment.Vms.Select(x => (x.Build.Id, x.Urgent))));
        Assert.Equal((BuildKind.Vm, "web-01"), Assert.Single(environment.Missing.Select(x => (x.Build.Kind, x.Build.Name))));
        Assert.Null(environment.Findings);
    }

    private async Task<JsonObject> UploadAsync(string name, string time = VmFile.Time, string release = "24.04", bool isImported = true, params string[] packages)
    {
        using var error = new StringWriter();
        _folder.Write("sbom.json", VmFile.Create(time: time, release: release, packages: packages));
        Assert.True(await UploadCommand.RunAsync(_host.CreateClient(), new FileInfo(_folder.GetPath("sbom.json")), name, null, false, null, [], (_, _) => Task.CompletedTask, _output, error, Token, isVm: true) == UploadCommand.Done, error.ToString());
        var vm = Hub.Server.Projects.Single(x => x["name"]!.GetValue<string>() == name);
        if (Hub.Server.Components.TryAdd(FakeHub.GetId(vm), []))
        {
            Hub.AddComponent(vm, "ubuntu", release, null)["classifier"] = "OPERATING_SYSTEM";
        }

        if (isImported)
        {
            vm["lastBomImport"] = _host.Time.Now.ToUnixTimeMilliseconds();
        }

        return vm;
    }

    private async Task LinkAsync(string place, params string[] paths)
    {
        using var error = new StringWriter();
        Assert.True(await Collector.Environments.LinkCommand.RunAsync(_host.CreateClient(), place, paths, null, null, false, _output, error, Token) == Collector.Environments.LinkCommand.Done, error.ToString());
    }

    /// <summary>The first time, the page does not wait until all SBOMs were read.</summary>
    private async Task<IReadOnlyList<VmSummary>> GetVmsAsync(CommandHost? host = null)
    {
        while (true)
        {
            var vms = await GetAsync<IReadOnlyList<VmSummary>>("vms", host);
            if (vms.All(x => (x.Build.Id == null) || (x.System != null)))
            {
                return vms;
            }

            await Task.Delay(50, Token);
        }
    }

    private async Task<T> GetAsync<T>(string address, CommandHost? host = null) => (await GetAnswerAsync<T>(address, host)).Content;

    private async Task<IReadOnlyList<string>> GetProblemsAsync<T>(string address) => (await GetAnswerAsync<T>(address)).Problems;

    private async Task<Answer<T>> GetAnswerAsync<T>(string address, CommandHost? host = null)
    {
        var type = (JsonTypeInfo<Answer<T>>)ApiJsonContext.Default.GetTypeInfo(typeof(Answer<T>))!;
        return (await (host ?? _host).Client.GetFromJsonAsync($"api/{address}", type, Token))!;
    }
}
