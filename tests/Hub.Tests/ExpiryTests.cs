using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Tests;
using Yextly.Vardhall.Collector.Uploads;
using Yextly.Vardhall.Hub.Expiry;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;
using EnvironmentFile = Yextly.Vardhall.Collector.Tests.EnvironmentFile;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What the database keeps about the expiry, and what the worker does with it.</summary>
public sealed class ExpiryTests : IAsyncLifetime
{
    private const string Shop = $"containers/{EnvironmentFile.Shop}/2.0";

    private SignInHost _host = null!;
    private Visitor _administrator = null!;
    private string _mark = "";
    private string _read = "";
    private string _retire = "";
    private DateTimeOffset _start;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await SignInHost.StartAsync();
        (_administrator, _) = await _host.SignInFirstAsync();
        _start = _host.Time.Now;
        _mark = (await _administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest("tests mark", KeyPurpose.Mark, new DateOnly(2026, 6, 1)))).Key;
        _retire = (await _administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest("tests retire", KeyPurpose.Retire, new DateOnly(2026, 6, 1)))).Key;
        _read = (await _administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest("tests read", KeyPurpose.Read, new DateOnly(2026, 6, 1)))).Key;
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task TheFirstRoundGivesEachActiveBuildAndEachLinkTheFullTime()
    {
        AddBuilds();
        _host.Hub.AddBuild("APPLICATION", "agent", "0", active: false);
        await LinkAsync(null, Shop);
        await _host.Database.ReadAsync<int>("UPDATE links SET \"EndsAt\" = \"EndsAt\" - interval '60 days'; SELECT 1");
        Assert.False((await ReadPageAsync()).HasStarted);
        _host.Time.Now = _start.AddHours(2);

        // Two at the same moment, as after a start
        await Task.WhenAll(RunWorkerAsync(), RunWorkerAsync());

        var record = await GetRecordAsync();
        Assert.Equal(["applications/cart/1", "applications/cart/2", "bundles/suite/1", Shop], record.Builds.Values.Select(x => x.Build.Path).Order(StringComparer.Ordinal));
        Assert.All(record.Builds.Values, x => Assert.Equal((_start.AddHours(2).AddDays(30), "Vardhall", (DateTimeOffset?)null), (x.EndsAt, x.RenewedBy, x.AnnouncedAt)));
        Assert.Equal(_start.AddHours(2).AddDays(30), Assert.Single(await GetLinksAsync()).EndsAt);
        Assert.Contains(_host.Lines, x => x.Contains("The time of 4 active builds and of all links started. Each of them counts for 30 days.", StringComparison.Ordinal));
        Assert.True((await ReadPageAsync()).HasStarted);
        await _host.RestartAsync();
        Assert.Equal(record.StartedAt, (await GetRecordAsync()).StartedAt);
    }

    /// <summary>AC-012 and AC-021 of the specification.</summary>
    [Fact]
    public async Task AfterAStopOfFortyDaysEverythingIsAnnouncedFirst()
    {
        var cart = AddBuilds();
        await LinkAsync(null, Shop);
        await RunWorkerAsync();

        _host.Time.Now = _start.AddDays(40);
        await RunWorkerAsync();

        var page = await ReadPageAsync();
        Assert.Equal((EndState.Soon, _start.AddDays(47)), (Assert.Single(page.Reports).State, page.Reports[0].EndsAt));
        Assert.Equal((EndState.Soon, _start.AddDays(47), "cart", "1"), (Assert.Single(page.Builds).State, page.Builds[0].EndsAt, page.Builds[0].Build.Name, page.Builds[0].Build.Version));

        await PassAsync(46);
        Assert.Equal((EndState.Soon, EndState.Soon), await GetStatesAsync());

        await PassAsync(47);
        Assert.Equal((EndState.Over, EndState.Over), await GetStatesAsync());
        var overview = await ReadAsync<Overview>("overview");
        Assert.Equal(["test"], overview.OverEnvironments);
        Assert.Equal(1, overview.OverBuilds);
        // It only counts
        Assert.True(cart["active"]!.GetValue<bool>());

        async Task<(EndState, EndState)> GetStatesAsync()
        {
            var now = await ReadPageAsync();
            return (Assert.Single(now.Reports).State, Assert.Single(now.Builds).State);
        }
    }

    [Fact]
    public async Task AStopInTheMiddleOfAnAnnouncementMakesItLonger()
    {
        AddBuilds();
        await RunWorkerAsync();
        await PassAsync(25);
        Assert.Equal(_start.AddDays(30), Assert.Single((await ReadPageAsync()).Builds).EndsAt);

        _host.Time.Now = _start.AddDays(29);
        await RunWorkerAsync();

        // It was announced on day 23, and four days do not count
        Assert.Equal(_start.AddDays(34), Assert.Single((await ReadPageAsync()).Builds).EndsAt, TimeSpan.FromHours(4));
        Assert.Contains(_host.Lines, x => x.StartsWith("Vardhall was stopped", StringComparison.Ordinal));
    }

    /// <summary>The key of the plugin can lose its access. Then everything seems to be gone.</summary>
    [Fact]
    public async Task WithoutAnyBuildNothingIsForgotten()
    {
        AddBuilds();
        await RunWorkerAsync();
        _host.Time.Now = _start.AddDays(31);
        _host.Hub.Override = x => x.RequestUri!.AbsolutePath.EndsWith("/v1/project", StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]", Encoding.UTF8, "application/json"), Headers = { { "X-Total-Count", "0" } } } : null;
        await RunWorkerAsync();
        Assert.Equal(4, (await GetRecordAsync()).Builds.Count);
        Assert.Contains(_host.Lines, x => x.StartsWith("Dependency-Track shows no build at all", StringComparison.Ordinal));

        _host.Hub.Override = _ => null;
        await RunWorkerAsync();
        Assert.Equal(EndState.Soon, Assert.Single((await ReadPageAsync()).Builds).State);
    }

    [Fact]
    public async Task ARenewalEndsAnAnnouncementAndIsKept()
    {
        AddBuilds();
        await LinkAsync(null, Shop);
        await RunWorkerAsync();
        await PassAsync(24);
        Assert.NotNull(Assert.Single(await GetLinksAsync()).AnnouncedAt);
        Assert.NotNull((await GetRecordAsync()).Builds.Values.Single(x => x.Build.Path == "applications/cart/1").AnnouncedAt);
        // The newest one stays, so nobody has to know about its time
        Assert.Null((await GetRecordAsync()).Builds.Values.Single(x => x.Build.Path == "applications/cart/2").AnnouncedAt);

        var paths = new[] { "applications/cart/1", "environments/test" };
        // Two at the same moment do not disturb each other
        await Task.WhenAll(RenewAsync(90, paths), RenewAsync(90, [.. paths.Reverse()]), RunWorkerAsync());
        await RenewAsync(null, paths);
        await _host.RestartAsync();

        var link = Assert.Single(await GetLinksAsync());
        var build = (await GetRecordAsync()).Builds.Values.Single(x => x.Build.Path == "applications/cart/1");
        Assert.Equal((_host.Time.Now.AddDays(90), null, "Key tests mark"), (link.EndsAt, link.AnnouncedAt, link.RenewedBy));
        Assert.Equal((_host.Time.Now.AddDays(90), null, "Key tests mark"), (build.EndsAt, build.AnnouncedAt, build.RenewedBy));
        // Nobody said again what runs there
        Assert.Equal(_start, link.DataFrom);
        var page = await ReadPageAsync();
        Assert.Empty(page.Reports);
        Assert.Empty(page.Builds);
        Assert.Equal(0, await _host.Database.ReadAsync<long>("SELECT count(*) FROM audit_entries WHERE \"Action\" LIKE 'Brought back%'"));
    }

    /// <summary>"vardhall link" calculates from the time that it read. A pin at the same moment must not get lost.</summary>
    [Fact]
    public async Task AReportNeverMakesALongerPinShorter()
    {
        AddBuilds();
        await LinkAsync(null, Shop);
        await RunWorkerAsync();

        await _host.UseAsync(async x =>
        {
            Task? renewal = null;
            await x.GetRequiredService<IPlaceStore>().ChangeAsync(ItemKind.Environment, "test", null, old =>
            {
                renewal = x.GetRequiredService<IExpiryStore>().RenewAsync([], [("test", old!.Links[0])], _start.AddDays(90), [], "Key b", Token);
                // Long enough for the pin to be saved, if nothing makes it wait
                Thread.Sleep(1000);
                return PlaceEditor.Link(old, ItemKind.Environment, "test", [old.Links[0].Target], null, TimeSpan.FromDays(30), _start.AddDays(1), "Key a");
            }, [], "Key a", Token);
            await renewal!;
        });

        Assert.Equal(_start.AddDays(90), Assert.Single(await GetLinksAsync()).EndsAt);
    }

    [Fact]
    public async Task TwoRoundsAfterAStopDelayTheAnnouncementsOnce()
    {
        AddBuilds();
        await RunWorkerAsync();
        await PassAsync(25);
        var record = await GetRecordAsync();
        var announced = record.Builds.Values.Single(x => x.AnnouncedAt != null).AnnouncedAt!.Value;
        _host.Time.Now = record.LastRoundAt!.Value.AddDays(3);

        var isDone = new List<bool>();
        await _host.UseAsync(async x =>
        {
            var store = x.GetRequiredService<IExpiryStore>();
            isDone.AddRange(await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => store.DelayAnnouncementsAsync(record.LastRoundAt.Value, TimeSpan.FromDays(7), Token))));
        });

        Assert.Equal([false, false, true], isDone.Order());
        Assert.Equal(announced.AddDays(3), (await GetRecordAsync()).Builds.Values.Single(x => x.AnnouncedAt != null).AnnouncedAt);
    }

    [Fact]
    public async Task AnAnnouncementEndsWhenTheBuildRunsSomewhere()
    {
        AddBuilds();
        await RunWorkerAsync();
        await PassAsync(25);
        Assert.NotNull((await GetRecordAsync()).Builds.Values.Single(x => x.Build.Path == "applications/cart/1").AnnouncedAt);

        await LinkAsync(null, "applications/cart/1");
        await RunWorkerAsync();

        Assert.All((await GetRecordAsync()).Builds.Values, x => Assert.Null(x.AnnouncedAt));
    }

    /// <summary>What was over before a stop stays over, also in the database.</summary>
    [Fact]
    public async Task WhatWasOverIsNotAnnouncedAgain()
    {
        AddBuilds();
        await LinkAsync(null, Shop);
        await RunWorkerAsync();
        await PassAsync(31);
        var before = await GetRecordAsync();

        _host.Time.Now = _host.Time.Now.AddDays(9);
        await RunWorkerAsync();

        var page = await ReadPageAsync();
        Assert.Equal((EndState.Over, EndState.Over), (Assert.Single(page.Reports).State, Assert.Single(page.Builds).State));
        Assert.Equal(before.Builds.Values.Select(x => x.AnnouncedAt), (await GetRecordAsync()).Builds.Values.Select(x => x.AnnouncedAt));
    }

    [Fact]
    public async Task ABuildThatCameBackIsInTheAuditLog()
    {
        AddBuilds();
        _host.Hub.AddBuild("APPLICATION", "agent", "0", active: false);

        await RenewAsync(null, "applications/agent/0", "applications/cart/1");

        var line = (await _administrator.GetAsync<AuditPage>("GET", "api/audit")).Lines.Single(x => x.Action == "Brought back by renewing");
        Assert.Equal(("Key tests mark", "applications/agent/0"), (line.Actor, line.Subject));
    }

    [Fact]
    public async Task ABuildThatIsGoneIsForgottenWhenItsTimeIsOver()
    {
        AddBuilds();
        var gone = _host.Hub.AddBuild("APPLICATION", "agent", "0");
        await RunWorkerAsync();
        _host.Hub.Server.Projects.Remove(gone);
        await PassAsync(29);
        Assert.Equal(5, (await GetRecordAsync()).Builds.Count);

        await PassAsync(31);

        Assert.Equal(4, (await GetRecordAsync()).Builds.Count);
    }

    /// <summary>AC-010 and AC-024 of the specification.</summary>
    [Fact]
    public async Task WithTheExpiryOnWhatIsOverBecomesInactive()
    {
        var cart = AddBuilds();
        await RunWorkerAsync();
        await LinkAsync(null, Shop);
        await TurnOnAsync();

        await PassAsync(29);
        Assert.All(_host.Hub.Server.Projects, x => Assert.True(x["active"]!.GetValue<bool>()));
        await PassAsync(31);
        await RunWorkerAsync();

        Assert.False(cart["active"]!.GetValue<bool>());
        // The others are the newest ones
        Assert.Equal(3, _host.Hub.Server.Projects.Count(x => x["active"]!.GetValue<bool>()));
        Assert.Equal([("Vardhall", "applications/cart/1")], await ReadAuditAsync("Made inactive what is over or replaced"));

        await RenewAsync(null, "applications/cart/1");
        await RunWorkerAsync();
        Assert.True(cart["active"]!.GetValue<bool>());
        Assert.Equal([("Key tests mark", "applications/cart/1")], await ReadAuditAsync("Brought back by renewing"));
    }

    /// <summary>Its findings would stay open for ever, because no upload replaces it any more.</summary>
    [Fact]
    public async Task ADeviceFromBeforeEndsWhenItsVmHasAnSbom()
    {
        var before = _host.Hub.AddBuild("DEVICE", "web-01", "22.04", latest: true);
        var alone = _host.Hub.AddBuild("DEVICE", "web-02", "22.04");
        var vm = _host.Hub.AddBuild("DEVICE", "web-01", "(vm)");
        var import = vm["lastBomImport"]!.DeepClone();
        vm.Remove("lastBomImport");
        await RunWorkerAsync();
        await TurnOnAsync();
        await RunWorkerAsync();
        Assert.True(before["active"]!.GetValue<bool>());

        vm["lastBomImport"] = import;
        await RunWorkerAsync();

        Assert.Equal([false, true, true], new[] { before, alone, vm }.Select(x => x["active"]!.GetValue<bool>()));
    }

    /// <summary>They were applications for the version before this one, so their retirements are too.</summary>
    [Fact]
    public async Task TheUpdateSwitchesNoOldDeviceOnOrOff()
    {
        await RunWorkerAsync();
        await TurnOnAsync();
        var off = _host.Hub.AddBuild("DEVICE", "router", "1.0", active: false);
        var latest = _host.Hub.AddBuild("DEVICE", "router", "1.1", latest: true, active: false, tags: "env:test");
        var retired = _host.Hub.AddBuild("DEVICE", "camera", "1", active: false, tags: "prune");
        var ended = _host.Hub.AddBuild("DEVICE", "camera", "2");
        var active = _host.Hub.AddBuild("DEVICE", "sensor", "1");
        var newer = _host.Hub.AddBuild("DEVICE", "sensor", "2");
        // Longer ago than a retirement without its build is kept
        await _host.Database.ReadAsync<int>("""
            INSERT INTO builds ("Kind", "Key", "Version", "Name", "EndsAt", "RenewedAt", "RenewedBy", "RetiredAt", "RetiredBy")
            SELECT 'Application', 'CAMERA', x, 'camera', '2024-01-01', '2024-01-01', 'Key a', '2024-01-01', 'Key a' FROM unnest(ARRAY['1', '2']) AS x;
            SELECT 1
            """);

        await RunWorkerAsync();
        await RunWorkerAsync();

        Assert.Equal([false, false, false, false, true, true], new[] { off, latest, retired, ended, active, newer }.Select(x => x["active"]!.GetValue<bool>()));
        Assert.Equal("prune", Assert.Single(retired["tags"]!.AsArray())!["name"]!.GetValue<string>());
    }

    /// <summary>It would only lose the retirement, and stay inactive.</summary>
    [Fact]
    public async Task TheOldPathOfARetiredDeviceBringsItBack()
    {
        var camera = _host.Hub.AddBuild("DEVICE", "camera", "1", active: false, tags: "prune");
        await RunWorkerAsync();
        await _host.Database.ReadAsync<int>("""
            DELETE FROM builds;
            INSERT INTO builds ("Kind", "Key", "Version", "Name", "EndsAt", "RenewedAt", "RenewedBy", "RetiredAt", "RetiredBy")
            VALUES ('Application', 'CAMERA', '1', 'camera', now(), now(), 'Key a', now(), 'Key a');
            SELECT 1
            """);
        var request = new LinkRequest { Place = "environments/test", Paths = ["applications/camera/1"] };

        foreach (var isDryRun in new[] { true, false })
        {
            var result = await Connect().LinkAsync(request with { IsDryRun = isDryRun }, isLinking: true, Token);
            Assert.Equal(["applications/camera/1"], result.Back);
            Assert.Empty(result.NotChecked);
        }

        await RunWorkerAsync();
        Assert.True(camera["active"]!.GetValue<bool>());
        Assert.Equal(["env:test"], camera["tags"]!.AsArray().Select(x => x!["name"]!.GetValue<string>()));
        Assert.DoesNotContain((await GetRecordAsync()).Builds.Values, x => x.RetiredAt != null);
    }

    /// <summary>The first call after the update can come before the first round, which changes the link.</summary>
    [Fact]
    public async Task AnOldLinkToADeviceThatIsOverIsNotRenewed()
    {
        _host.Hub.AddBuild("DEVICE", "router", "1.0");
        _host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0", latest: true);
        await LinkAsync(null, Shop);
        await RunWorkerAsync();
        await TurnOnAsync();
        await _host.Database.ReadAsync<int>($"""
            INSERT INTO links ("Id", "PlaceId", "Kind", "Name", "Version", "RenewedAt", "RenewedBy", "EndsAt", "AnnouncedAt")
            SELECT gen_random_uuid(), "Id", 'Application', 'Router', '1.0', '{_start.AddDays(-50):O}', 'Key a', '{_start.AddDays(-20):O}', '{_start.AddDays(-30):O}' FROM places;
            SELECT 1
            """);

        foreach (var isDryRun in new[] { true, false })
        {
            var result = await Connect().RenewAsync(new RenewRequest { Paths = ["environments/test"], IsDryRun = isDryRun }, Token);
            Assert.Equal([Shop], result.Renewed.Select(x => x.Path));
            Assert.Equal(("vms/router", true), (Assert.Single(result.Skipped).Path, result.Skipped[0].NeedsAttention));
        }

        Assert.Equal(_start.AddDays(-20), Assert.Single(await GetLinksAsync(), x => x.Target.Kind == ItemKind.Vm).EndsAt);
    }

    /// <summary>The new path is about the same device.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADeviceRetiredAsAnApplicationComesBackAsAVm(bool isLinked)
    {
        var camera = _host.Hub.AddBuild("DEVICE", "camera", "1", active: false, tags: "prune");
        await RunWorkerAsync();
        await _host.Database.ReadAsync<int>("""
            DELETE FROM builds;
            INSERT INTO builds ("Kind", "Key", "Version", "Name", "EndsAt", "RenewedAt", "RenewedBy", "RetiredAt", "RetiredBy")
            VALUES ('Application', 'CAMERA', '1', 'camera', now(), now(), 'Key a', now(), 'Key a');
            SELECT 1
            """);

        if (isLinked)
        {
            Assert.Equal(["applications/camera/1"], (await LinkAsync(null, "vms/camera")).Back);
        }
        else
        {
            Assert.Equal(["vms/camera"], (await RetireAsync(new RetireRequest { Paths = ["vms/camera"], IsUndo = true })).Changed);
        }

        await RunWorkerAsync();
        Assert.DoesNotContain((await GetRecordAsync()).Builds.Values, x => x.RetiredAt != null);
        Assert.Equal(isLinked, camera["active"]!.GetValue<bool>());
    }

    /// <summary>It stays while something has it, while something runs on it, and while it still uploads.</summary>
    [Theory]
    [InlineData("environments/test", "vms/web-01")]
    [InlineData("clusters/cluster-1", "vms/web-01")]
    [InlineData("vms/web-01", Shop)]
    public async Task AVmEndsAfterItsLastLinkAndItsOwnTime(string place, string path)
    {
        var upload = (await _administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest("tests upload", KeyPurpose.Upload, new DateOnly(2026, 6, 1)))).Key;
        _host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0", latest: true);
        await UploadAsync();
        var vm = _host.Hub.Server.Projects[^1];
        await RunWorkerAsync();
        await TurnOnAsync();
        await PassAsync(20);
        await Connect().LinkAsync(new LinkRequest { Place = place, Paths = [path] }, isLinking: true, Token);

        // Its own time is over, and the link holds it
        await PassAsync(42);
        Assert.True(vm["active"]!.GetValue<bool>());
        Assert.Empty((await ReadPageAsync()).Builds);

        // The other way round
        await UploadAsync();
        await PassAsync(65);
        Assert.True(vm["active"]!.GetValue<bool>());
        Assert.Equal(EndState.Over, Assert.Single((await ReadPageAsync()).Reports).State);
        Assert.Equal((EndState.Soon, "web-01"), (Assert.Single((await ReadPageAsync()).Builds).State, (await ReadPageAsync()).Builds[0].Build.Name));

        await PassAsync(74);
        Assert.False(vm["active"]!.GetValue<bool>());

        // The next upload brings it back
        await UploadAsync();
        await RunWorkerAsync();
        Assert.True(vm["active"]!.GetValue<bool>());

        Task<UploadReceipt> UploadAsync() => new VardhallClient(_host.Client, _host.Client.BaseAddress!, upload).UploadAsync(SbomUpload.Create(Encoding.UTF8.GetBytes(VmFile.Create(time: _host.Time.Now.ToString("O"))), "web-01", null, false, null, isVm: true), Token);
    }

    /// <summary>The report arrived after the hub read the links, and its time can even be over.</summary>
    [Fact]
    public async Task AVmThatSomebodyJustLinkedIsNotRetired()
    {
        await LinkAsync(1, "vms/WEB-01");
        _host.Time.Now = _start.AddDays(2);

        var place = new Place { Kind = ItemKind.Vm, Name = "web-01", IsKindKnown = true, Links = [] };
        var retirement = new Retirement(new LinkTarget(ItemKind.Vm, "web-01", ""), [], null);
        foreach (var (builds, places) in new (Retirement[], Place[])[] { ([retirement], []), ([], [place]) })
        {
            var error = await Assert.ThrowsAsync<Yextly.Vardhall.Collector.CollectionException>(() => _host.UseAsync(x => x.GetRequiredService<IExpiryStore>().RetireAsync(builds, places, "Key a", Token)));
            Assert.Equal("Somebody just reported that vms/WEB-01 is still needed by environments/test.", error.Message);
        }
    }

    /// <summary>The hub read the places before, so it did not choose that one.</summary>
    [Theory]
    [InlineData("vms/web-01", "Vm")]
    [InlineData("clusters/web-01", "Cluster")]
    public async Task WhatSomebodyJustReportedSomethingOnIsNotRetired(string path, string kind)
    {
        _host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0", latest: true);
        await Connect().LinkAsync(new LinkRequest { Place = path, Paths = [Shop] }, isLinking: true, Token);
        var retirement = new Retirement(new LinkTarget(Enum.Parse<ItemKind>(kind), "WEB-01", ""), [], null);

        var error = await Assert.ThrowsAsync<Yextly.Vardhall.Collector.CollectionException>(() => _host.UseAsync(x => x.GetRequiredService<IExpiryStore>().RetireAsync([retirement], [], "Key a", Token)));

        Assert.Equal($"Somebody just reported what {path} runs.", error.Message);
        Assert.DoesNotContain((await GetRecordAsync()).Builds.Values, x => x.RetiredAt != null);
    }

    /// <summary>What runs on a VM has its own links, so the one of the VM does not hold it.</summary>
    [Fact]
    public async Task ALinkedVmDoesNotHoldWhatRanOnIt()
    {
        var old = _host.Hub.AddBuild("APPLICATION", "agent", "1");
        _host.Hub.AddBuild("APPLICATION", "agent", "2", latest: true);
        await Connect().LinkAsync(new LinkRequest { Place = "vms/web-01", Paths = ["applications/agent/1"] }, isLinking: true, Token);
        await LinkAsync(200, "vms/web-01");
        await RunWorkerAsync();
        await TurnOnAsync();

        await PassAsync(29);
        Assert.True(old["active"]!.GetValue<bool>());
        await PassAsync(39);
        Assert.False(old["active"]!.GetValue<bool>());
    }

    /// <summary>It is from before Vardhall knew VMs, and nobody can renew it.</summary>
    [Fact]
    public async Task AnOldDeviceStaysAsItIs()
    {
        var (active, inactive) = (_host.Hub.AddBuild("DEVICE", "camera", "1"), _host.Hub.AddBuild("DEVICE", "router", "1", active: false));
        await RunWorkerAsync();
        await TurnOnAsync();

        await PassAsync(45);

        Assert.True(active["active"]!.GetValue<bool>());
        Assert.False(inactive["active"]!.GetValue<bool>());
        Assert.Empty((await ReadPageAsync()).Builds);
    }

    /// <summary>What a report holds goes when nobody repeats the report, and never without an announcement.</summary>
    [Fact]
    public async Task WithTheExpiryOnAReportThatIsOverHoldsNothing()
    {
        var old = _host.Hub.AddBuild("APPLICATION", "agent", "1");
        _host.Hub.AddBuild("APPLICATION", "agent", "2", latest: true);
        await LinkAsync(null, "applications/agent/1");
        await RunWorkerAsync();
        await TurnOnAsync();

        _host.Time.Now = _start.AddDays(40);
        await RunWorkerAsync();
        await PassAsync(46);
        Assert.True(old["active"]!.GetValue<bool>());

        await PassAsync(48);
        Assert.False(old["active"]!.GetValue<bool>());

        // It runs there again
        await LinkAsync(null, "applications/agent/1");
        await RunWorkerAsync();
        Assert.True(old["active"]!.GetValue<bool>());
    }

    /// <summary>The hub stops while Dependency-Track is changed.</summary>
    [Fact]
    public async Task AStopDoesNotLoseWhatEnded()
    {
        var builds = await AddOverAsync();
        using var stop = new CancellationTokenSource();
        var last = builds[1]["uuid"]!.GetValue<string>();
        _host.Hub.Override = x =>
        {
            if (x.RequestUri!.AbsolutePath.EndsWith(last, StringComparison.Ordinal))
            {
                stop.Cancel();
            }

            return null;
        };

        await _host.UseAsync(async x =>
        {
            try
            {
                await x.GetRequiredService<LinkWorker>().RunOnceAsync(stop.Token);
            }
            catch (OperationCanceledException)
            {
                // The hub stops
            }
        });
        _host.Hub.Override = _ => null;
        await RunWorkerAsync();

        Assert.All(builds, x => Assert.False(x["active"]!.GetValue<bool>()));
        Assert.Equal(["applications/a/1", "applications/b/1"], (await ReadAuditAsync("Made inactive what is over or replaced")).SelectMany(x => x.Subject.Split(", ")).Order(StringComparer.Ordinal));
    }

    /// <summary>Dependency-Track does not answer while the hub stops. The end of the host would come before the entry in the audit log.</summary>
    [Fact]
    public async Task AStopDoesNotWaitForeverForTheLastEnd()
    {
        var builds = await AddOverAsync();
        var last = builds[1]["uuid"]!.GetValue<string>();
        var never = new TaskCompletionSource();
        using var stop = new CancellationTokenSource();
        _host.Hub.Override = x =>
        {
            // Its first request reads it. Before that, a stop would leave it out
            if (x.RequestUri!.AbsolutePath.EndsWith(last, StringComparison.Ordinal))
            {
                _host.Hub.Slow = (last, never.Task);
                stop.Cancel();
            }

            return null;
        };

        await _host.UseAsync(async x =>
        {
            var worker = x.GetRequiredService<LinkWorker>();
            worker.LastWait = TimeSpan.FromSeconds(1);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.RunOnceAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(60), Token));
        });

        Assert.Equal([("Vardhall", "applications/a/1")], await ReadAuditAsync("Made inactive what is over or replaced"));
    }

    /// <summary>Dependency-Track did it, and its answer did not arrive.</summary>
    [Fact]
    public async Task AnEndWithoutAnAnswerIsRecordedInTheNextRound()
    {
        var builds = await AddOverAsync();
        var first = builds[0]["uuid"]!.GetValue<string>();
        _host.Hub.Override = x =>
        {
            if ((x.Method != HttpMethod.Patch) || !x.RequestUri!.AbsolutePath.EndsWith(first, StringComparison.Ordinal))
            {
                return null;
            }

            builds[0]["active"] = false;
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        };

        await RunWorkerAsync();
        Assert.Equal([("Vardhall", "applications/b/1")], await ReadAuditAsync("Made inactive what is over or replaced"));
        _host.Hub.Override = _ => null;
        await RunWorkerAsync();

        Assert.Equal(["applications/a/1", "applications/b/1"], (await ReadAuditAsync("Made inactive what is over or replaced")).Select(x => x.Subject).Order(StringComparer.Ordinal));
    }

    /// <summary>The order is always the same, so the ones after it would never have their turn.</summary>
    [Fact]
    public async Task ABuildThatAlwaysFailsDoesNotStopTheOthers()
    {
        var builds = await AddOverAsync();
        var requests = FailFor(builds[0]);

        await RunWorkerAsync();

        Assert.Equal([true, false], builds.Select(x => x["active"]!.GetValue<bool>()));
        Assert.Equal(1, requests());
        Assert.Equal([("Vardhall", "applications/b/1")], await ReadAuditAsync("Made inactive what is over or replaced"));
    }

    /// <summary>What is needed again and stays inactive is worse than what stays active for too long.</summary>
    [Fact]
    public async Task NothingEndsWhileSomethingNeededCannotComeBack()
    {
        var builds = await AddOverAsync();
        await RunWorkerAsync();
        await RenewAsync(null, "applications/a/1");
        builds[1]["active"] = true;
        FailFor(builds[0]);

        await RunWorkerAsync();

        Assert.Equal([false, true], builds.Select(x => x["active"]!.GetValue<bool>()));
    }

    /// <summary>The order would otherwise be the same in every round, and those after them would never have their turn.</summary>
    [Fact]
    public async Task WhatFailedComesLastInTheNextRound()
    {
        var builds = Enumerable.Range(1, 7).Select(x => _host.Hub.AddBuild("APPLICATION", $"agent-{x}", "1")).ToArray();
        await RunWorkerAsync();
        await LinkAsync(null, [.. Enumerable.Range(1, 7).Select(x => $"applications/agent-{x}/1")]);
        FailFor(builds[..6]);

        await RunWorkerAsync();
        await RunWorkerAsync();
        Assert.Empty(EnvironmentTags.GetNames(GetTags(builds[6])));
        await RunWorkerAsync();

        Assert.Equal(["test"], EnvironmentTags.GetNames(GetTags(builds[6])));
    }

    [Fact]
    public async Task WhatFailedOnceHasAnotherTurnAlthoughOthersAlwaysFail()
    {
        var builds = Enumerable.Range(1, 6).Select(x => _host.Hub.AddBuild("APPLICATION", $"agent-{x}", "1")).ToArray();
        await RunWorkerAsync();
        await LinkAsync(null, [.. Enumerable.Range(1, 6).Select(x => $"applications/agent-{x}/1")]);
        FailFor(builds);
        await RunWorkerAsync();
        await RunWorkerAsync();
        FailFor(builds[..3]);

        await RunWorkerAsync();
        await RunWorkerAsync();

        Assert.All(builds[3..], x => Assert.Equal(["test"], EnvironmentTags.GetNames(GetTags(x))));
    }

    [Fact]
    public async Task WhatIsOverEndsAlthoughOtherChangesAlwaysFail()
    {
        var over = await AddOverAsync();
        var builds = Enumerable.Range(1, 3).Select(x => _host.Hub.AddBuild("APPLICATION", $"agent-{x}", "1")).ToArray();
        await LinkAsync(null, [.. Enumerable.Range(1, 3).Select(x => $"applications/agent-{x}/1")]);
        FailFor(builds);

        await RunWorkerAsync();
        await RunWorkerAsync();

        Assert.All(over, x => Assert.False(x["active"]!.GetValue<bool>()));
    }

    /// <summary>What is needed could not come back, so nothing may end. The other changes do not depend on it.</summary>
    [Fact]
    public async Task OtherChangesGoOnAlthoughWhatIsNeededAlwaysFails()
    {
        var over = await AddOverAsync();
        var needed = Enumerable.Range(1, 3).Select(x => _host.Hub.AddBuild("APPLICATION", $"agent-{x}", "1")).ToArray();
        foreach (var build in needed)
        {
            build["active"] = false;
        }

        var other = _host.Hub.AddBuild("APPLICATION", "lamp", "1");
        await LinkAsync(null, [.. Enumerable.Range(1, 3).Select(x => $"applications/agent-{x}/1"), "applications/lamp/1"]);
        var requests = FailFor(needed);

        await RunWorkerAsync();

        Assert.Equal(3, requests());
        Assert.Equal(["test"], EnvironmentTags.GetNames(GetTags(other)));
        Assert.All(over, x => Assert.True(x["active"]!.GetValue<bool>()));
    }

    [Fact]
    public async Task WhenDependencyTrackIsAwayNotEveryBuildIsTried()
    {
        var builds = Enumerable.Range(1, 6).Select(x => _host.Hub.AddBuild("APPLICATION", $"agent-{x}", "1")).ToArray();
        await RunWorkerAsync();
        await LinkAsync(null, [.. Enumerable.Range(1, 6).Select(x => $"applications/agent-{x}/1")]);
        var requests = FailFor(builds);

        await RunWorkerAsync();

        Assert.Equal(3, requests());
    }

    /// <summary>The report has nothing new, but it counts again.</summary>
    [Fact]
    public async Task AReportAfterTheEndTellsTheWorkerAtOnce()
    {
        var old = _host.Hub.AddBuild("APPLICATION", "agent", "1");
        _host.Hub.AddBuild("APPLICATION", "agent", "2", latest: true);
        await LinkAsync(null, "applications/agent/1");
        await RunWorkerAsync();
        await TurnOnAsync();
        await PassAsync(31);
        Assert.False(old["active"]!.GetValue<bool>());
        Assert.Equal([("Vardhall", "environments/test")], await ReadAuditAsync("Reports are over, because nobody repeated them"));

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        // The first report told it too, and that must be over
        var last = (await GetRecordAsync()).LastRoundAt;
        _host.Time.Now = _host.Time.Now.AddMinutes(1);
        await _host.UseAsync(x => x.GetRequiredService<LinkWorker>().StartAsync(Token));
        while ((await GetRecordAsync()).LastRoundAt == last)
        {
            await Task.Delay(50, limit.Token);
        }

        Assert.False(old["active"]!.GetValue<bool>());
        Assert.Empty((await LinkAsync(null, "applications/agent/1")).Added);

        while (!old["active"]!.GetValue<bool>() || (await ReadAuditAsync("Made active again what is needed")).Count == 0)
        {
            await Task.Delay(50, limit.Token);
        }

        await _host.UseAsync(x => x.GetRequiredService<LinkWorker>().StopAsync(Token));
        Assert.Equal([("Vardhall", "applications/agent/1")], await ReadAuditAsync("Made active again what is needed"));
    }

    /// <summary>The report and the end of the retirement are saved together, or none of them.</summary>
    [Fact]
    public async Task AReportTakesBackTheRetirementOrIsNotSaved()
    {
        AddBuilds();
        await RunWorkerAsync();
        await RetireAsync(new RetireRequest { Paths = ["applications/cart/1"] });
        await _host.Database.ReadAsync<int>("ALTER TABLE builds ADD CONSTRAINT none_back CHECK (\"RetiredAt\" IS NOT NULL OR \"Key\" <> 'CART' OR \"Version\" <> '1'); SELECT 1");
        await Assert.ThrowsAsync<HubException>(() => LinkAsync(null, "applications/cart/1"));
        Assert.Empty(await GetLinksAsync());

        await _host.Database.ReadAsync<int>("ALTER TABLE builds DROP CONSTRAINT none_back; SELECT 1");
        Assert.Equal(["applications/cart/1"], (await LinkAsync(null, "applications/cart/1")).Back);
        Assert.Equal([("Key tests mark", "applications/cart/1")], await ReadAuditAsync("Took a retirement back"));
    }

    /// <summary>Nobody sees an announcement while it is off, so it starts when the mode changes.</summary>
    [Fact]
    public async Task WhatATagRetiredStaysWhileTheExpiryIsOff()
    {
        var marked = _host.Hub.AddBuild("APPLICATION", "agent", "1", latest: true, tags: "prune");
        await RunWorkerAsync();
        await _host.Database.ReadAsync<int>("UPDATE expiry SET \"Mode\" = 'Off'; SELECT 1");
        await PassAsync(9);
        Assert.True(marked["active"]!.GetValue<bool>());

        // The session of the administrator is over after that time
        await _host.UseAsync(async x =>
        {
            var someone = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new(System.Security.Claims.ClaimTypes.Name, "administrator")], "test"));
            Assert.Null(await x.GetRequiredService<ExpiryService>().ChangeAsync(someone, CheckMode.Count, Token));
        });
        await RunWorkerAsync();
        await PassAsync(15);
        Assert.True(marked["active"]!.GetValue<bool>());
        await PassAsync(17);
        Assert.False(marked["active"]!.GetValue<bool>());
    }

    /// <summary>With a database, and also when the mode is off.</summary>
    [Fact]
    public async Task TheCommandEndsWhatOnlyATagRetired()
    {
        var marked = _host.Hub.AddBuild("APPLICATION", "agent", "1", latest: true, tags: "prune");
        await RunWorkerAsync();
        await _host.Database.ReadAsync<int>("UPDATE expiry SET \"Mode\" = 'Off'; SELECT 1");

        Assert.Equal(["applications/agent/1"], (await RetireAsync(new RetireRequest { Paths = ["applications/agent/1"] })).Changed);
        await RunWorkerAsync();

        Assert.False(marked["active"]!.GetValue<bool>());
        Assert.NotEqual("Vardhall", Assert.Single((await GetRecordAsync()).Builds.Values, x => x.RetiredAt != null).RetiredBy);
    }

    /// <summary>Either the report takes the retirement back, or the retirement sees the report.</summary>
    [Fact]
    public async Task AReportAndARetirementAtTheSameMomentDoNotBothCount()
    {
        AddBuilds();
        await RunWorkerAsync();
        Task<LinkResult> link;
        Task<RetireResult> retire;
        await using (var connection = new Npgsql.NpgsqlConnection(_host.Database.ConnectionString))
        {
            await connection.OpenAsync(Token);
            await using var transaction = await connection.BeginTransactionAsync(Token);
            await using var hold = new Npgsql.NpgsqlCommand("SELECT 1 FROM builds FOR UPDATE", connection, transaction);
            await hold.ExecuteNonQueryAsync(Token);
            retire = RetireAsync(new RetireRequest { Paths = ["applications/cart/1"] });
            await _host.Database.WaitForLocksAsync(1);
            link = LinkAsync(null, "applications/cart/1");
            await _host.Database.WaitForLocksAsync(2);
        }

        await retire;
        Assert.Equal(["applications/cart/1"], (await link).Back);
        Assert.DoesNotContain((await GetRecordAsync()).Builds.Values, x => x.RetiredAt != null);
    }

    /// <summary>The hub read the builds before somebody else reported them.</summary>
    [Fact]
    public async Task WhatRunsMeanwhileIsNotRetired()
    {
        AddBuilds();
        await LinkAsync(null, "applications/cart/1", "clusters/cluster-1");

        await _host.UseAsync(async x =>
        {
            var store = x.GetRequiredService<IExpiryStore>();
            foreach (var build in new[] { new LinkTarget(ItemKind.Application, "Cart", "1"), new LinkTarget(ItemKind.Cluster, "Cluster-1", "1.33") })
            {
                var refusal = await Assert.ThrowsAsync<Collector.CollectionException>(() => store.RetireAsync([new Retirement(build, [], null)], [], "Key a", Token));
                Assert.Contains("environments/test", refusal.Message, StringComparison.Ordinal);
            }
        });
        Assert.DoesNotContain((await GetRecordAsync()).Builds.Values, x => x.RetiredAt != null);
    }

    [Fact]
    public async Task WithTheExpiryOnAnOldClusterEndsWithItsNewSbomAndSharedContentStays()
    {
        var old = _host.Hub.AddBuild("PLATFORM", "cluster-1", "1.33");
        var cluster = _host.Hub.AddBuild("PLATFORM", "cluster-1", "1.34", latest: true);
        (old["purl"], cluster["purl"]) = ("pkg:k8s/k8s.io%2Fkubernetes@1.33", "pkg:k8s/k8s.io%2Fkubernetes@1.34");
        var shop = _host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "1.0");
        _host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0", latest: true);
        var over = _host.Hub.Server.AddBundle("suite", "1", (EnvironmentFile.Shop, "1.0", []));
        var running = _host.Hub.Server.AddBundle("suite", "2", (EnvironmentFile.Shop, "1.0", []));
        _host.Hub.Server.AddBundle("suite", "3", (EnvironmentFile.Shop, "2.0", []))["isLatest"] = true;
        await LinkAsync(300, "bundles/suite/2");
        await RunWorkerAsync();
        Assert.True(old["active"]!.GetValue<bool>());

        await TurnOnAsync();
        await PassAsync(31);

        Assert.Equal((false, true, false, true, true), (Is(old), Is(cluster), Is(over), Is(running), Is(shop)));

        static bool Is(System.Text.Json.Nodes.JsonObject x) => x["active"]!.GetValue<bool>();
    }

    /// <summary>While it was off, nobody could see what ends.</summary>
    [Fact]
    public async Task AfterTheExpiryWasOffEverythingIsAnnouncedFirst()
    {
        var cart = AddBuilds();
        await RunWorkerAsync();
        await PassAsync(31);
        Assert.Equal(EndState.Over, Assert.Single((await ReadPageAsync()).Builds).State);
        await ChangeAsync(CheckMode.Off);
        await PassAsync(40);

        await ChangeAsync(CheckMode.On);
        await RunWorkerAsync();
        await PassAsync(45);
        Assert.True(cart["active"]!.GetValue<bool>());
        Assert.Equal(EndState.Soon, Assert.Single((await ReadPageAsync()).Builds).State);

        await PassAsync(49);
        Assert.False(cart["active"]!.GetValue<bool>());

        Task ChangeAsync(CheckMode mode) => _host.UseAsync(x => x.GetRequiredService<ExpiryService>().ChangeAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin")], "test")), mode, Token));
    }

    [Theory]
    [InlineData(CheckMode.Off)]
    [InlineData(CheckMode.Count)]
    [InlineData(CheckMode.On)]
    public async Task ARetirementWorksInEveryModeAndIsKept(CheckMode mode)
    {
        var cart = AddBuilds();
        await LinkAsync(null, Shop);
        await RunWorkerAsync();
        await _host.Database.ReadAsync<int>($"UPDATE expiry SET \"Mode\" = '{mode}'; SELECT 1");
        var request = new RetireRequest { Paths = ["environments/test", "applications/cart/1"] };

        Assert.Equal(["environments/test", "applications/cart/1"], (await RetireAsync(request with { IsDryRun = true })).Changed);
        Assert.Empty(await ReadAuditAsync("Retired"));
        await Task.WhenAll(RetireAsync(request), RetireAsync(request), RunWorkerAsync());
        await _host.RestartAsync();
        await RunWorkerAsync();

        Assert.False(cart["active"]!.GetValue<bool>());
        Assert.Empty(await GetLinksAsync());
        Assert.Equal([("Key tests retire", "environments/test, applications/cart/1")], await ReadAuditAsync("Retired"));
        Assert.Empty(await ReadAuditAsync("Made inactive what is over or replaced"));

        await RetireAsync(new RetireRequest { Paths = ["applications/cart/1"], IsUndo = true });
        await RunWorkerAsync();
        Assert.True(cart["active"]!.GetValue<bool>());
        Assert.Equal([("Key tests retire", "applications/cart/1")], await ReadAuditAsync("Took a retirement back"));
        Assert.Equal(_host.Time.Now.AddDays(30), (await GetRecordAsync()).Builds.Values.Single(x => x.Build.Path == "applications/cart/1").EndsAt, TimeSpan.FromHours(1));
    }

    [Fact]
    public async Task TheRetirementsOfAnEarlierVersionAreTakenOverOnce()
    {
        var marked = _host.Hub.AddBuild("APPLICATION", "agent", "1", latest: true, tags: "prune");
        AddBuilds();
        await Task.WhenAll(RunWorkerAsync(), RunWorkerAsync());
        await RunWorkerAsync();
        // The pages say it first
        Assert.True(marked["active"]!.GetValue<bool>());
        Assert.Contains((await ReadPageAsync()).Builds, x => x.Build.Name == "agent");
        var record = await GetRecordAsync();
        Assert.True(record.HasRetirements);
        Assert.Equal("applications/agent/1", Assert.Single(record.Builds.Values, x => x.RetiredAt != null).Build.Path);

        // From now on, only the command counts, so the tag of somebody in Dependency-Track goes away
        var tagged = _host.Hub.AddBuild("APPLICATION", "agent", "2", tags: "prune");
        await RunWorkerAsync();
        Assert.True(tagged["active"]!.GetValue<bool>());
        Assert.Empty(tagged["tags"]!.AsArray());

        await PassAsync(8);
        Assert.False(marked["active"]!.GetValue<bool>());
    }

    [Fact]
    public async Task OnlyAnAdministratorTurnsTheExpiryOff()
    {
        AddBuilds();
        await RunWorkerAsync();
        // The sessions would be over after a jump
        await _host.Database.ReadAsync<int>("UPDATE builds SET \"EndsAt\" = \"EndsAt\" - interval '27 days'; SELECT 1");
        var (viewer, _, _) = await _host.AddAsync(_administrator, "grace", Role.Viewer);
        var (editor, _, _) = await _host.AddAsync(_administrator, "ada", Role.Editor);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.SendAsync("PUT", "api/expiry", new ExpiryChange(CheckMode.Off))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.SendAsync("PUT", "api/expiry", new ExpiryChange(CheckMode.Off))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.SendAsync("PUT", "api/expiry", new ExpiryChange(CheckMode.On))).Status);
        foreach (var mode in new CheckMode?[] { null, (CheckMode)9 })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await _administrator.SendAsync("PUT", "api/expiry", new ExpiryChange(mode))).Status);
        }

        Assert.Equal(CheckMode.Count, (await GetRecordAsync()).Mode);
        Assert.Single((await ReadPageAsync()).Builds);

        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("PUT", "api/expiry", new ExpiryChange(CheckMode.Off))).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("PUT", "api/expiry", new ExpiryChange(CheckMode.Off))).Status);

        var page = (await _administrator.GetAsync<Answer<ExpiryInfo>>("GET", "api/expiry")).Content;
        Assert.Equal((CheckMode.Off, "admin", 0), (page.Mode, page.ChangedBy, page.Builds.Count));
        Assert.Single((await _administrator.GetAsync<AuditPage>("GET", "api/audit")).Lines, x => x.Action == "Turned off the expiry");
    }

    [Fact]
    public async Task WithoutTheTimesTheRestOfThePagesIsShown()
    {
        AddBuilds();
        await LinkAsync(null, Shop);
        await RunWorkerAsync();
        await _host.Database.ReadAsync<int>("ALTER TABLE builds RENAME TO builds_away; SELECT 1");
        _host.Time.Now = _host.Time.Now.AddMinutes(6);

        var answer = await _administrator.GetAsync<Answer<EnvironmentDetail>>("GET", "api/environment?name=test");

        Assert.Null(answer.Content.Reports);
        Assert.Single(answer.Content.Containers);
        Assert.Contains(answer.Problems, x => x.StartsWith("What ends soon could not be read, so nothing here says it.", StringComparison.Ordinal));
        await Assert.ThrowsAsync<HubException>(() => RenewAsync(null, "environments/test"));
    }

    private static IEnumerable<string> GetTags(System.Text.Json.Nodes.JsonObject build) => build["tags"]!.AsArray().Select(x => x!["name"]!.GetValue<string>());

    /// <returns>How many changes of these builds were tried.</returns>
    private Func<int> FailFor(params System.Text.Json.Nodes.JsonObject[] builds)
    {
        var count = 0;
        _host.Hub.Override = x =>
        {
            if ((x.Method != HttpMethod.Patch) || !builds.Any(b => x.RequestUri!.AbsolutePath.EndsWith(b["uuid"]!.GetValue<string>(), StringComparison.Ordinal)))
            {
                return null;
            }

            count++;
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        };
        return () => count;
    }

    // Two that are over, before the round that ends them
    private async Task<System.Text.Json.Nodes.JsonObject[]> AddOverAsync()
    {
        System.Text.Json.Nodes.JsonObject[] builds = [_host.Hub.AddBuild("APPLICATION", "a", "1"), _host.Hub.AddBuild("APPLICATION", "b", "1")];
        _host.Hub.AddBuild("APPLICATION", "a", "2", latest: true);
        _host.Hub.AddBuild("APPLICATION", "b", "2", latest: true);
        await RunWorkerAsync();
        await _host.Database.ReadAsync<int>("UPDATE builds SET \"EndsAt\" = \"EndsAt\" - interval '40 days', \"AnnouncedAt\" = \"RenewedAt\" - interval '9 days'; UPDATE expiry SET \"Mode\" = 'On'; SELECT 1");
        return builds;
    }

    private System.Text.Json.Nodes.JsonObject AddBuilds()
    {
        _host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0", latest: true);
        _host.Hub.AddBuild("APPLICATION", "cart", "2", latest: true);
        // Otherwise nobody knows whether the old one is inside of the container
        _host.Hub.Server.AddBundle("suite", "1", (EnvironmentFile.Shop, "2.0", [("cart", "2")]))["isLatest"] = true;
        return _host.Hub.AddBuild("APPLICATION", "cart", "1");
    }

    private async Task PassAsync(int day)
    {
        // The worker comes every hour. A test that did it too would be slow, so only the time of the last round is changed
        while (_host.Time.Now < _start.AddDays(day))
        {
            _host.Time.Now = _host.Time.Now.AddDays(1);
            await _host.Database.ReadAsync<int>($"UPDATE expiry SET \"LastRoundAt\" = '{_host.Time.Now.AddHours(-1):O}'; SELECT 1");
            await RunWorkerAsync();
        }
    }

    private Task RunWorkerAsync() => _host.UseAsync(x => x.GetRequiredService<LinkWorker>().RunOnceAsync(Token));

    private async Task<ExpiryRecord> GetRecordAsync()
    {
        ExpiryRecord? record = null;
        await _host.UseAsync(async x => record = await x.GetRequiredService<IExpiryStore>().GetAsync(Token));
        return record!;
    }

    private async Task<IReadOnlyList<PlaceLink>> GetLinksAsync()
    {
        IReadOnlyList<Place>? places = null;
        await _host.UseAsync(async x => places = await x.GetRequiredService<IPlaceStore>().GetAsync(Token));
        return [.. places!.SelectMany(x => x.Links)];
    }

    private VardhallClient Connect() => new(_host.Client, _host.Client.BaseAddress!, _mark);

    private Task<LinkResult> LinkAsync(int? days, params string[] paths) => Connect().LinkAsync(new LinkRequest { Place = "environments/test", Paths = paths, Days = days }, isLinking: true, Token);

    private Task<RenewResult> RenewAsync(int? days, params string[] paths) => Connect().RenewAsync(new RenewRequest { Paths = paths, Days = days }, Token);

    private Task<RetireResult> RetireAsync(RetireRequest request) => new VardhallClient(_host.Client, _host.Client.BaseAddress!, _retire).RetireAsync(request, Token);

    // As an administrator does it, without a session that would be over after a jump
    private Task<int> TurnOnAsync() => _host.Database.ReadAsync<int>("UPDATE expiry SET \"Mode\" = 'On'; SELECT 1");

    private async Task<List<(string Actor, string Subject)>> ReadAuditAsync(string action)
    {
        List<(string, string)>? lines = null;
        await _host.UseAsync(async x => lines = [.. (await x.GetRequiredService<VardhallDbContext>().AuditEntries.Where(e => e.Action == action).OrderBy(e => e.Subject).ToListAsync(Token)).Select(e => (e.Actor, e.Subject!))]);
        return lines!;
    }

    private Task<ExpiryInfo> ReadPageAsync() => ReadAsync<ExpiryInfo>("expiry");

    // With a key, because a session ends sooner
    private async Task<T> ReadAsync<T>(string address)
    {
        // A reading is kept for a while
        _host.Time.Now = _host.Time.Now.AddMinutes(6);
        var reader = _host.CreateVisitor();
        reader.Key = _read;
        return (await reader.GetAsync<Answer<T>>("GET", $"api/{address}")).Content;
    }
}
