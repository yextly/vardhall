using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Expiry;
using Yextly.Vardhall.Hub.Links;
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
    private DateTimeOffset _start;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await SignInHost.StartAsync();
        (_administrator, _) = await _host.SignInFirstAsync();
        _start = _host.Time.Now;
        _mark = (await _administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest("tests mark", KeyPurpose.Mark, new DateOnly(2026, 6, 1)))).Key;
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
            }, "Key a", Token);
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
        foreach (var mode in new CheckMode?[] { null, CheckMode.On })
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
