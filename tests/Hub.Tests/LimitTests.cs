using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;
using Timestamp = Google.Protobuf.WellKnownTypes.Timestamp;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>Who can change the limits of an instance, to what, and what then changes.</summary>
public sealed class LimitTests : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vardhall-").FullName;
    private SignInHost _host = null!;
    private Visitor _administrator = null!;
    private AuthenticatorApp _app = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await SignInHost.StartAsync("--support-dates", await WriteDatesAsync());
        (_administrator, _app) = await _host.SignInFirstAsync();
    }

    public async ValueTask DisposeAsync()
    {
        // Null when there is no database, and the test was skipped
        await (_host?.DisposeAsync() ?? ValueTask.CompletedTask);
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task NobodyHasToSetAny()
    {
        var list = await GetAsync();

        Assert.Equal(LimitCatalog.All.Select(x => (x.Name, x.Default)), list.Limits.Select(x => (x.Name, x.Value)));
        Assert.All(list.Limits, x => Assert.Equal((false, null, null), (x.IsLessStrict(x.Value) || x.IsIgnored, x.ChangedBy, x.ChangedAt)));
    }

    [Theory]
    [InlineData(8, 7, EndState.Live)]
    [InlineData(8, 8, EndState.Soon)]
    [InlineData(7, 7, EndState.Soon)]
    public async Task AReportEndsSoonFromTheChosenDayOn(int left, int warning, EndState expected)
    {
        await SetAsync((LimitNames.Expiry, 60), (LimitNames.ExpiryWarning, warning));
        await _host.UseAsync(x => x.GetRequiredService<LinkWorker>().RunOnceAsync(Token));
        await _host.UseAsync(async x =>
        {
            var target = new LinkTarget(ItemKind.Container, "registry.example/shop", "1.0");
            await x.GetRequiredService<IPlaceStore>().ChangeAsync(ItemKind.Environment, "test", null, old => PlaceEditor.Link(old, ItemKind.Environment, "test", [target], null, TimeSpan.FromDays(left), _host.Time.Now, "Key a"), [], "Key a", Token).ConfigureAwait(false);
        });

        Assert.Equal(expected, Assert.Single((await ReadAsync<EnvironmentDetail>("environment?name=test")).Reports!).State);
        Assert.Equal(expected, Assert.Single(await ReadAsync<IReadOnlyList<EnvironmentSummary>>("environments")).Reports);
        Assert.Equal(expected == EndState.Live ? [] : ["test"], (await ReadAsync<Overview>("overview")).EndingEnvironments);
    }

    [Theory]
    [InlineData(44, SupportState.Supported)]
    [InlineData(45, SupportState.EndsSoon)]
    public async Task SupportEndsSoonFromTheChosenDayOn(int days, SupportState expected)
    {
        var build = _host.Hub.AddBuild("APPLICATION", "Orders", "1", tags: "env:test");
        _host.Hub.AddComponent(build, "Quill", "3.0", "pkg:nuget/Quill@3.0");
        Assert.Equal(SupportState.EndsSoon, Assert.Single((await ReadAsync<SupportList>("support")).Items).State);

        await SetAsync((LimitNames.SupportEndsSoon, days));

        Assert.Equal(expected, Assert.Single((await ReadAsync<SupportList>("support")).Items).State);
        Assert.Equal(expected, (await ReadAsync<SupportDetail>("support-line?product=quill&line=3")).Summary.State);
        Assert.Equal(expected, Assert.Single((await ReadAsync<BuildDetail>($"builds/{FakeHub.GetId(build)}")).Support!.Rows).State);
        // Only what ends soon needs an exception
        var (status, _) = await _administrator.SendAsync("POST", "api/exceptions", new ExceptionRequest("quill", "3", ["test"], false, ExceptionCause.Obligation, null, "Ada", "Not reachable", Today.AddYears(1), Today.AddDays(5)));
        Assert.Equal(expected == SupportState.EndsSoon, status == HttpStatusCode.NoContent);
    }

    [Theory]
    [InlineData(19, true)]
    [InlineData(20, false)]
    public async Task SupportDatesAreOldAfterTheChosenDays(int days, bool isOld)
    {
        await using var dates = new SupportPlugin();
        await using var cloud = new PlatformPlugin("invented-cloud", "Invented Cloud", "pkg:generic/invented-cloud/");
        dates.Validity.ConfirmedAt = cloud.Validity.ConfirmedAt = Timestamp.FromDateTimeOffset(_host.Time.Now.AddDays(-20));
        dates.Add("Quill", "pkg:nuget/Quill", ("1", ""));
        await dates.StartAsync();
        await cloud.StartAsync();
        await RestartAsync("--plugins", $"{_host.PluginAddress},{dates.Address},{cloud.Address}");

        await SetAsync((LimitNames.SupportDataAge, days));

        Assert.Equal(isOld, (await _administrator.GetAsync<Answer<SupportList>>("GET", "api/support")).Problems.Any(x => x.Contains("so newer ones are missing", StringComparison.Ordinal)));
        Assert.Equal(isOld, (await _administrator.GetAsync<Answer<RetirementList>>("GET", "api/platforms/invented-cloud")).Problems.Any(x => x.Contains("so newer ones are missing", StringComparison.Ordinal)));
    }

    /// <summary>Such as another copy of Vardhall, or a change whose connection broke before its end.</summary>
    [Fact]
    public async Task AChangeThatNobodySawCountsAfterAMinuteAndTheLastValuesStayWithoutADatabase()
    {
        await _host.Database.ReadAsync<int>("""INSERT INTO limits VALUES ('expiry-days', 60, 'ada', now()); SELECT 1""");
        Assert.Equal(30, await ReadLimitAsync());

        _host.Time.Now += LimitCache.Lifetime;
        Assert.Equal(60, await ReadLimitAsync());

        await _host.Database.ReadAsync<int>("ALTER TABLE limits RENAME TO limits_away; SELECT 1");
        _host.Time.Now += LimitCache.Lifetime;
        Assert.Equal(60, await ReadLimitAsync());
        Assert.Equal(60, await ReadLimitAsync());
        Assert.Single(_host.Lines, IsWarning);
        _host.Time.Now += LimitCache.Lifetime;
        Assert.Equal(60, await ReadLimitAsync());
        Assert.Equal(2, _host.Lines.Count(IsWarning));

        static bool IsWarning(string line) => line.StartsWith("The limits cannot be read again", StringComparison.Ordinal);

        async Task<int> ReadLimitAsync()
        {
            var days = 0;
            await _host.UseAsync(async x => days = (await x.GetRequiredService<LimitCache>().GetAsync(Token).ConfigureAwait(false)).Expiry.Days);
            return days;
        }
    }

    [Theory]
    [InlineData(40, true)]
    [InlineData(41, false)]
    public async Task AnSbomIsShortFromTheChosenPercentageOn(int percent, bool isShort)
    {
        AddBuild("1.0", 1, 10);
        var current = AddBuild("1.1", 2, 6);

        await SetAsync((LimitNames.ShortSbom, percent));

        Assert.Equal(isShort, (await ReadAsync<BuildDetail>($"builds/{FakeHub.GetId(current)}")).Shorter != null);

        JsonObject AddBuild(string version, int day, int components)
        {
            var build = _host.Hub.AddBuild("APPLICATION", "Orders", version);
            build["lastBomImport"] = new DateTimeOffset(2025, 12, day, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
            foreach (var number in Enumerable.Range(0, components))
            {
                _host.Hub.AddComponent(build, $"Part{number}", "1.0", $"pkg:nuget/Part{number}@1.0");
            }

            return build;
        }
    }

    [Fact]
    public async Task AChangeStaysAfterARestartAndIsInTheLog()
    {
        await SetAsync((LimitNames.Expiry, 200), (LimitNames.SupportEndsSoon, 180));

        await RestartAsync();

        var limits = (await GetAsync()).Limits.ToDictionary(x => x.Name);
        Assert.Equal((200, true, "admin"), (limits[LimitNames.Expiry].Value, limits[LimitNames.Expiry].IsLessStrict(200), limits[LimitNames.Expiry].ChangedBy));
        Assert.Equal((180, false), (limits[LimitNames.SupportEndsSoon].Value, limits[LimitNames.SupportEndsSoon].IsLessStrict(180)));
        Assert.Equal(_host.Time.Now, limits[LimitNames.SupportEndsSoon].ChangedAt);
        Assert.Contains(_host.Lines, x => x.Contains("The limit expiry-days is 200. Its default is 30.", StringComparison.Ordinal));
        Assert.DoesNotContain(_host.Lines, x => x.Contains("The limit short-sbom-percent", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EachChangeHasItsOwnEntryInTheAuditLog()
    {
        await SetAsync((LimitNames.Expiry, 60), (LimitNames.ShortSbom, 40));
        await SetAsync((LimitNames.Expiry, 30), (LimitNames.ShortSbom, 40));

        Assert.Equal(
        [
            ("admin", "Changed a limit", LimitNames.Expiry, "30 (default)", "60"),
            ("admin", "Changed a limit", LimitNames.ShortSbom, "50 (default)", "40"),
            ("admin", "Set a limit back to its default", LimitNames.Expiry, "60", "30 (default)"),
        ], await GetEntriesAsync());
        // Set back is the same as never set, so a later version can bring another default
        Assert.Equal(1L, await _host.Database.ReadAsync<long>("SELECT count(*) FROM limits"));
    }

    [Fact]
    public async Task WithoutAnEntryInTheLogNothingIsChanged()
    {
        await _host.Database.ReadAsync<int>("ALTER TABLE audit_entries ADD CONSTRAINT full_disk CHECK (false) NOT VALID; SELECT 1");

        var (status, _) = await SendAsync(_administrator, (await GetAsync()).Version, """{"expiry-days":60}""");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.All((await GetAsync()).Limits, x => Assert.Equal(x.Default, x.Value));
    }

    [Fact]
    public async Task AWrongValueChangesNothing()
    {
        var version = (await GetAsync()).Version;
        // One host for all of them, because each one takes seconds to start
        foreach (var (limits, reason) in new[]
        {
            ("""{"expiry-days":60,"expiri-days":60}""", "expiri-days"),
            ("""{"expiry-days":60,"support-data-age-days":0}""", "support-data-age-days has to be a whole number from 1 to 365."),
            ("""{"expiry-days":60,"support-data-age-days":366}""", "support-data-age-days has to be a whole number from 1 to 365."),
            ("""{"expiry-days":60,"support-data-age-days":"week"}""", "support-data-age-days has to be a whole number from 1 to 365."),
            ("""{"expiry-days":60,"support-data-age-days":"30"}""", "support-data-age-days has to be a whole number from 1 to 365."),
            ("""{"expiry-days":60,"support-data-age-days":1.5}""", "support-data-age-days has to be a whole number from 1 to 365."),
            ("""{"expiry-days":60,"support-data-age-days":1e400}""", "support-data-age-days has to be a whole number from 1 to 365."),
            ("""{"expiry-days":60,"support-data-age-days":null}""", "support-data-age-days has to be a whole number from 1 to 365."),
            ("""{"expiry-days":60,"expiry-days":61}""", "says it twice"),
            ("""{"expiry-days":60,"urgent-likelihood-percent":0.09}""", "urgent-likelihood-percent has to be a number from 0.1 to 20, with two decimals at most."),
            ("""{"expiry-days":60,"urgent-likelihood-percent":20.01}""", "urgent-likelihood-percent has to be a number from 0.1 to 20, with two decimals at most."),
            ("""{"expiry-days":60,"urgent-likelihood-percent":5.125}""", "urgent-likelihood-percent has to be a number from 0.1 to 20, with two decimals at most."),
            ("""{"expiry-days":60,"urgent-likelihood-percent":0.5}""", "urgent-likelihood-severe-percent would be 1, and urgent-likelihood-percent 0.5."),
            ("""{"expiry-days":60,"urgent-likelihood-percent":5,"low-risk-likelihood-percent":5.01}""", "low-risk-likelihood-percent would be 5.01, and urgent-likelihood-percent 5."),
            ("""{"expiry-days":7}""", "expiry-warning-days would be 7, and expiry-days 7. The first one has to be lower than the second one."),
            ("null", "does not know"),
        })
        {
            var (status, body) = await SendAsync(_administrator, version, limits);

            Assert.True(status == HttpStatusCode.BadRequest, $"{limits}: {status} {body}");
            Assert.Contains(reason, body, StringComparison.Ordinal);
            Assert.All((await GetAsync()).Limits, x => Assert.Equal(x.Default, x.Value));
        }
    }

    /// <summary>Only the values after the change have to fit, whatever their order in it is.</summary>
    [Fact]
    public async Task TheLikelihoodsCanBeTheSameAndHaveDecimals()
    {
        await SetAsync((LimitNames.SevereLikelihood, 0.25m), (LimitNames.LowRiskLikelihood, 0.25m), (LimitNames.UrgentLikelihood, 0.25m));

        var values = (await GetAsync()).Limits.ToDictionary(x => x.Name, x => x.Value);
        Assert.Equal((0.25m, 0.25m, 0.25m), (values[LimitNames.UrgentLikelihood], values[LimitNames.SevereLikelihood], values[LimitNames.LowRiskLikelihood]));
        // The stored value of the other one counts too
        var (status, body) = await SignInHost.SendLimitsAsync(_administrator, (LimitNames.SevereLikelihood, 0.26m));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("urgent-likelihood-severe-percent would be 0.26, and urgent-likelihood-percent 0.25.", body, StringComparison.Ordinal);
    }

    /// <summary>Such as after somebody changed the table by hand. Nobody knows which one is wrong.</summary>
    [Fact]
    public async Task StoredLikelihoodsThatDoNotFitHaveTheirDefaults()
    {
        await _host.Database.ReadAsync<int>("INSERT INTO limits VALUES ('urgent-likelihood-percent', 2, 'ada', now()), ('low-risk-likelihood-percent', 5, 'ada', now()), ('expiry-days', 60, 'ada', now()); SELECT 1");
        await RestartAsync();

        var limits = (await GetAsync()).Limits.ToDictionary(x => x.Name);
        Assert.Equal((10m, 1m, 1m, 60m), (limits[LimitNames.UrgentLikelihood].Value, limits[LimitNames.SevereLikelihood].Value, limits[LimitNames.LowRiskLikelihood].Value, limits[LimitNames.Expiry].Value));
        Assert.Equal((true, true), (limits[LimitNames.UrgentLikelihood].IsIgnored, limits[LimitNames.LowRiskLikelihood].IsIgnored));

        Assert.Contains("The stored value of the limit low-risk-likelihood-percent does not count, because the likelihoods do not fit together, so its default of 1 counts.", (await _administrator.GetAsync<Answer<LimitList>>("GET", "api/limits")).Problems);

        await SetAsync((LimitNames.LowRiskLikelihood, 2));

        limits = (await GetAsync()).Limits.ToDictionary(x => x.Name);
        Assert.Equal((2m, 2m), (limits[LimitNames.UrgentLikelihood].Value, limits[LimitNames.LowRiskLikelihood].Value));
        // The other one counts again too, although nobody named it
        const string Unused = " (not used, because the likelihoods did not fit together)";
        Assert.Equal([("urgent-likelihood-percent", $"2{Unused}", "2"), ("low-risk-likelihood-percent", $"5{Unused}", "2")], (await GetEntriesAsync()).Select(x => (x.Item3, x.Item4, x.Item5)));
    }

    /// <summary>One pair that does not fit says nothing about the other limits.</summary>
    [Fact]
    public async Task AStoredExpiryThatDoesNotFitItsWarningHasItsDefault()
    {
        await _host.Database.ReadAsync<int>("INSERT INTO limits VALUES ('expiry-days', 10, 'ada', now()), ('expiry-warning-days', 10, 'ada', now()), ('urgent-likelihood-percent', 5, 'ada', now()); SELECT 1");
        await RestartAsync();

        var limits = (await GetAsync()).Limits.ToDictionary(x => x.Name);

        Assert.Equal((30m, 7m, 5m), (limits[LimitNames.Expiry].Value, limits[LimitNames.ExpiryWarning].Value, limits[LimitNames.UrgentLikelihood].Value));
        Assert.Equal((true, true, false), (limits[LimitNames.Expiry].IsIgnored, limits[LimitNames.ExpiryWarning].IsIgnored, limits[LimitNames.UrgentLikelihood].IsIgnored));
        Assert.Contains("The stored value of the limit expiry-days does not count, because the expiry and its warning do not fit together, so its default of 30 counts.", (await _administrator.GetAsync<Answer<LimitList>>("GET", "api/limits")).Problems);
    }

    [Fact]
    public async Task BothEndsOfEachRangeAreAccepted()
    {
        foreach (var get in new Func<LimitDefinition, decimal>[] { x => x.Minimum, x => x.Maximum })
        {
            await SetAsync([.. LimitCatalog.All.Select(x => (x.Name, get(x)))]);

            Assert.Equal(LimitCatalog.All.Select(get), (await GetAsync()).Limits.Select(x => x.Value));
        }
    }

    [Fact]
    public async Task OnlyAnAdministratorChangesThemAndEveryReaderSeesThem()
    {
        var version = (await GetAsync()).Version;
        var (viewer, _, _) = await _host.AddAsync(_administrator, "grace", Role.Viewer);
        var (editor, _, _) = await _host.AddAsync(_administrator, "ada", Role.Editor);
        List<Visitor> others = [viewer, editor];
        foreach (var purpose in Enum.GetValues<KeyPurpose>())
        {
            var key = _host.CreateVisitor();
            key.Key = (await _administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest($"{purpose}", purpose, Today.AddDays(30)))).Key;
            others.Add(key);
            Assert.Equal(purpose == KeyPurpose.Read ? HttpStatusCode.OK : HttpStatusCode.Forbidden, (await key.SendAsync("GET", "api/limits")).Status);
        }

        foreach (var other in others)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(other, version, """{"expiry-days":60}""")).Status);
        }

        Assert.Equal(30, (await viewer.GetAsync<Answer<LimitList>>("GET", "api/limits")).Content.Limits.Single(x => x.Name == LimitNames.Expiry).Value);
        Assert.Equal(30, (await editor.GetAsync<Answer<LimitList>>("GET", "api/limits")).Content.Limits.Single(x => x.Name == LimitNames.Expiry).Value);
    }

    [Fact]
    public async Task TheSecondOfTwoChangesIsRefused()
    {
        var version = (await GetAsync()).Version;

        var answers = await Task.WhenAll(
            SendAsync(_administrator, version, """{"expiry-days":60}"""),
            SendAsync(_administrator, version, """{"expiry-days":90}"""));

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], answers.Select(x => x.Status).Order());
        var value = (await GetAsync()).Limits.Single(x => x.Name == LimitNames.Expiry).Value;
        Assert.Equal(answers[0].Status == HttpStatusCode.NoContent ? 60 : 90, value);
        Assert.Single(await GetEntriesAsync());
    }

    [Fact]
    public async Task AStoredValueThatDoesNotCountAnyMoreCanBeCorrected()
    {
        await _host.Database.ReadAsync<int>("""INSERT INTO limits VALUES ('expiry-days', 4000, 'ada', now()), ('from-a-later-version', 1, 'ada', now()); SELECT 1""");
        await RestartAsync();

        var answer = await _administrator.GetAsync<Answer<LimitList>>("GET", "api/limits");
        var limit = answer.Content.Limits.Single(x => x.Name == LimitNames.Expiry);
        Assert.Equal((30, true), (limit.Value, limit.IsIgnored));
        Assert.Contains("expiry-days", Assert.Single(answer.Problems), StringComparison.Ordinal);
        Assert.Contains(_host.Lines, x => x.Contains("The stored value of the limit expiry-days", StringComparison.Ordinal));

        await SetAsync((LimitNames.Expiry, 30));

        Assert.Empty((await _administrator.GetAsync<Answer<LimitList>>("GET", "api/limits")).Problems);
        Assert.Equal("from-a-later-version", await _host.Database.ReadAsync<string>("SELECT \"Name\" FROM limits"));
    }

    /// <summary>What is there keeps its day.</summary>
    [Fact]
    public async Task NewDaysAreAtMostSoFarAwayAndOldOnesStay()
    {
        _host.Time.Now = new DateTimeOffset(2026, 1, 31, 12, 0, 0, TimeSpan.Zero);
        _administrator = _host.CreateVisitor();
        Assert.Equal(HttpStatusCode.OK, (await _administrator.SignInAsync("admin", SignInHost.Password, _app.GetCode())).Status);
        var build = _host.Hub.AddBuild("APPLICATION", "Orders", "1", tags: "env:test");
        var component = _host.Hub.AddComponent(build, "Quill", "3.0", "pkg:nuget/Quill@3.0");
        _host.Hub.AddFinding(build, component, "CVE-2026-1", "LOW", likelihood: 0.001, isExploited: false);
        _host.Hub.AddFinding(build, component, "CVE-2026-2", "LOW", likelihood: 0.001, isExploited: false);
        var old = Today.AddMonths(10);
        await MakeAllAsync("CVE-2026-1", [old, old, old], "old");

        // A different one for each, so none can take the place of another
        await SetAsync((LimitNames.AcceptedRisk, 1), (LimitNames.ExceptionReview, 2), (LimitNames.Key, 3));

        // From the last day of January
        DateOnly[] last = [new(2026, 2, 28), new(2026, 3, 31), new(2026, 4, 30)];
        foreach (var (address, request, reason) in CreateAll("CVE-2026-2", [.. last.Select(x => x.AddDays(1))], "new"))
        {
            var (status, body) = await _administrator.SendAsync("POST", address, request);
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Contains($"{reason} from now.", body, StringComparison.Ordinal);
        }

        var exception = Assert.Single((await ReadAsync<SupportDetail>("support-line?product=quill&line=3")).Exceptions);
        Assert.Equal(old, exception.ReviewOn);
        var review = $"api/exceptions/{exception.Id}/review";
        Assert.Equal(HttpStatusCode.BadRequest, (await _administrator.SendAsync("POST", review, new ExceptionReview("Still true", last[1].AddDays(1)))).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await _administrator.SendAsync("POST", review, new ExceptionReview("Still true", last[1]))).Status);
        var others = CreateAll("CVE-2026-2", last, "new").Where(x => x.Address != "api/exceptions").ToList();
        Assert.All(await Task.WhenAll(others.Select(x => _administrator.SendAsync("POST", x.Address, x.Request))), x => Assert.True((int)x.Status < 300, x.Body));

        var keys = await _administrator.GetAsync<IReadOnlyList<KeyInfo>>("GET", "api/keys");
        Assert.Equal([old, last[2]], keys.OrderByDescending(x => x.Name).Select(x => DateOnly.FromDateTime(x.ExpiresAt.UtcDateTime)));
        // The old decision still counts after the shorter time. The review of the exception was due the day before, so it covers nothing
        _host.Time.Now = _host.Time.Now.AddMonths(2).AddDays(1);
        _administrator = _host.CreateVisitor();
        Assert.Equal(HttpStatusCode.OK, (await _administrator.SignInAsync("admin", SignInHost.Password, _app.GetCode())).Status);
        Assert.Equal(["CVE-2026-2"], (await ReadAsync<FindingList>("vulnerabilities")).Items.Select(x => x.Vulnerability));

        async Task MakeAllAsync(string number, DateOnly[] days, string name)
        {
            foreach (var (address, request, _) in CreateAll(number, days, name))
            {
                var (status, body) = await _administrator.SendAsync("POST", address, request);
                Assert.True((int)status < 300, $"{address}: {status} {body}");
            }
        }

        static (string Address, object Request, string Reason)[] CreateAll(string number, DateOnly[] days, string name) =>
        [
            ("api/decisions", new DecisionRequest(number, "pkg:nuget/Quill@3.0", DecisionKind.RiskAccepted, DecisionScope.Everywhere, null, "x", days[0]), "An accepted risk needs a last day, at most 1 month"),
            ("api/exceptions", new ExceptionRequest("quill", "3", ["test"], false, ExceptionCause.Obligation, null, "Ada", "Not reachable", days[1].AddYears(3), days[1]), "The next review is needed, at most 2 months"),
            ("api/keys", new KeyRequest(name, KeyPurpose.Read, days[2]), "and at most 3 months"),
        ];
    }

    [Fact]
    public async Task NoKeyLastsLongerThanAYearWhateverTheOtherLimitsAre()
    {
        await SetAsync((LimitNames.AcceptedRisk, 24), (LimitNames.ExceptionReview, 24));

        Assert.Equal(HttpStatusCode.BadRequest, (await CreateAsync(Today.AddYears(1).AddDays(1))).Status);
        Assert.True((int)(await CreateAsync(Today.AddYears(1))).Status < 300);

        Task<(HttpStatusCode Status, string Body)> CreateAsync(DateOnly day) => _administrator.SendAsync("POST", "api/keys", new KeyRequest("ci", KeyPurpose.Read, day));
    }

    /// <summary>The wiki repeats the numbers, and nobody would notice when only one of the two changes.</summary>
    [Fact]
    public async Task TheWikiHasTheSameNumbers()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "Vardhall.slnx")))
        {
            folder = folder.Parent;
        }

        var lines = await File.ReadAllLinesAsync(Path.Combine(folder.FullName, "docs", "wiki", "Limits.md"), Token);

        Assert.Equal(
            LimitCatalog.All.Select(x => $"| `{x.Name}` | {LimitDefinition.Write(x.Default)} | {LimitDefinition.Write(x.Minimum)} to {LimitDefinition.Write(x.Maximum)} | {(x.IsLowerLessStrict ? "Lower" : x.Maximum > x.Default ? "Higher" : "Never")} |"),
            lines.Where(x => x.StartsWith("| `", StringComparison.Ordinal)).Select(x => string.Join('|', x.Split('|')[..5]) + "|"));
    }

    /// <summary>The browser stays signed in.</summary>
    private async Task RestartAsync(params string[] options)
    {
        await _host.RestartAsync(options).ConfigureAwait(false);
        var cookie = _administrator.Cookie;
        _administrator = _host.CreateVisitor();
        _administrator.Cookie = cookie;
    }

    private DateOnly Today => DateOnly.FromDateTime(_host.Time.Now.UtcDateTime);

    private async Task<LimitList> GetAsync() => (await _administrator.GetAsync<Answer<LimitList>>("GET", "api/limits").ConfigureAwait(false)).Content;

    private async Task<T> ReadAsync<T>(string address) => (await _administrator.GetAsync<Answer<T>>("GET", $"api/{address}").ConfigureAwait(false)).Content;

    private Task SetAsync(params (string Name, decimal Value)[] limits) => SignInHost.SetLimitsAsync(_administrator, limits);

    private static async Task<(HttpStatusCode Status, string Body)> SendAsync(Visitor visitor, string version, string limits)
    {
        using var content = new StringContent($$"""{"version":{{JsonSerializer.Serialize(version)}},"limits":{{limits}}}""", Encoding.UTF8, "application/json");
        return await visitor.SendAsync("PUT", "api/limits", content).ConfigureAwait(false);
    }

    private async Task<List<(string, string, string?, string?, string?)>> GetEntriesAsync()
    {
        List<(string, string, string?, string?, string?)> entries = [];
        await _host.UseAsync(async x => entries = [.. (await x.GetRequiredService<VardhallDbContext>().AuditEntries.AsNoTracking().Where(e => e.Action.Contains("limit")).OrderBy(e => e.Id).ToListAsync(Token).ConfigureAwait(false))
            .Select(e => (e.Actor, e.Action, e.Subject, e.Before, e.After))]).ConfigureAwait(false);
        return entries;
    }

    private async Task<string> WriteDatesAsync()
    {
        var file = Path.Combine(_folder, "own.json");
        await File.WriteAllTextAsync(file, """
            { "result": [{ "name": "quill", "label": "Quill", "identifiers": [{ "type": "purl", "id": "pkg:nuget/Quill" }], "releases": [
              { "name": "3", "isEol": false, "eolFrom": "2026-02-15" }] }] }
            """, Token).ConfigureAwait(false);
        return file;
    }
}
