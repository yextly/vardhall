using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;
using Yextly.Vardhall.Web.Client.Layout;
using Yextly.Vardhall.Web.Client.Pages;
using Yextly.Vardhall.Web.Client.Parts;
using Yextly.Vardhall.Web.Client.SignIn;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What the pages show for an answer of the host.</summary>
public sealed class PageTests : BunitContext
{
    private static readonly DateTimeOffset _readAt = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _moment = new(2026, 1, 1, 14, 30, 5, TimeSpan.FromHours(2));
    private static readonly BuildLink _orders = new() { Id = new Guid("018f3f5e-5d0a-7c44-9f3b-5a7c1f0e2d11"), Kind = BuildKind.Application, Name = "Orders", Version = "4.2.96", IsActive = true };

    private static readonly BuildLink _vm = new() { Id = new Guid("018f3f5e-5d0a-7c44-9f3b-5a7c1f0e2d12"), Kind = BuildKind.Vm, Name = "web-01", Version = "", IsActive = true };

    private readonly AnswerHandler _host = new();

    public PageTests()
    {
        // One second, the default, is too short on a busy computer. It only makes a failure slower
        DefaultWaitTimeout = TimeSpan.FromSeconds(30);
        // The browser keeps the choices of the reader
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(TimeProvider.System);
        Answer("limits", new LimitList("", InstanceLimits.Default.All));
        var limits = new LimitTexts(new HttpClient(_host, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") });
        // The layout does it in a browser. Nothing here has to wait for the network
        _ = limits.LoadAsync();
        Assert.True(limits.IsKnown);
        _host.Paths.Clear();
        Services.AddSingleton(limits);
        Services.AddSingleton<DisplaySettings>();
        Services.AddSingleton<PagePlace>();
        Services.AddSingleton(new PlatformMenu(new HttpClient(_host, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") }));
        Services.AddSingleton(new HubApi(new HttpClient(_host, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") }));
        Services.AddSingleton(new SessionState(new HttpClient(_host, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") }));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _host.Dispose();
        }

        base.Dispose(disposing);
    }

    [Fact]
    public void TheOverviewShowsTheFindingsInUse()
    {
        Answer("overview", CreateOverview() with { FindingsInUse = 1, Top = [CreateFinding() with { Vulnerability = "CVE-2026-1234" }] });

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Equal("1 vulnerability in use", page.Find("h1").TextContent));
        Assert.Equal("Newtonsoft.Json 12.0.1", page.Find(".findings a").TextContent);
        // The search has a page of its own
        Assert.Empty(page.FindAll("input, [role=search]"));
        Assert.Equal("High 7.5", page.Find(".findings .badge").TextContent);
        Assert.Equal("Not found", page.Find(".findings .next .badge").TextContent);
        Assert.Equal("https://www.cve.org/CVERecord?id=CVE-2026-1234", page.Find(".findings .outside").GetAttribute("href"));
        Assert.Equal(_readAt, Services.GetRequiredService<HubApi>().ReadAt);
    }

    [Fact]
    public void FindingsWithADecisionAreMentioned()
    {
        Answer("overview", CreateOverview() with { DecidedInUse = 2 });

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Equal("0 vulnerabilities in use", page.Find("h1").TextContent));
        Assert.Contains("2 vulnerabilities in use with a decision", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("reports no vulnerability", page.Markup, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Role.Viewer, false)]
    [InlineData(Role.Editor, true)]
    [InlineData(Role.Administrator, true)]
    public async Task OnlyWhoMayDecideSeesTheForm(Role role, bool isShown)
    {
        await SignInAsync(role);
        ShowFinding(CreateDetail() with { Decisions = [CreateDecision()] });

        var page = Render<FindingPage>(x => x.Add(p => p.TabId, "decisions"));

        page.WaitForAssertion(() => Assert.Contains("Never called", page.Markup, StringComparison.Ordinal));
        Assert.Equal(isShown, page.FindAll("form").Count == 1);
        Assert.Equal(isShown, page.FindAll("button").Any(x => x.TextContent == "Undo"));
    }

    [Fact]
    public async Task ADecisionIsSentAndTheFindingIsReadAgain()
    {
        await SignInAsync(Role.Editor);
        ShowFinding(CreateDetail() with { Builds = [new FindingBuild(_orders, false)] });
        var page = Render<FindingPage>(x => x.Add(p => p.TabId, "decisions"));
        page.WaitForAssertion(() => Assert.Single(page.FindAll("form")));
        _host.Answers["decisions"] = (HttpStatusCode.OK, """{"step":"Done"}""");
        ShowFinding(CreateDetail() with { Builds = [new FindingBuild(_orders, true)], Decisions = [CreateDecision()] });

        await page.FindAll("form select")[1].ChangeAsync(new ChangeEventArgs { Value = $"Product {_orders.Id}" });
        await page.Find("form textarea").ChangeAsync(new ChangeEventArgs { Value = "Never called" });
        await page.Find("form").SubmitAsync();

        page.WaitForAssertion(() => Assert.Contains("The decision counts now.", page.Markup, StringComparison.Ordinal));
        Assert.Contains("The vulnerability is not open in any build.", page.Markup, StringComparison.Ordinal);
        var sent = JsonSerializer.Deserialize(_host.Bodies.Single(), ApiJsonContext.Default.DecisionRequest);
        Assert.Equal(new DecisionRequest("CVE-2026-1", "x", DecisionKind.NotAffected, DecisionScope.Product, _orders.Id, "Never called", null), sent! with { Component = "x" });
    }

    [Theory]
    [InlineData(true, "Attackers use this vulnerability already")]
    [InlineData(false, "open again when attackers start")]
    public async Task WhoAcceptsARiskReadsWhatAttackersDo(bool isExploited, string expected)
    {
        await SignInAsync(Role.Editor);
        var detail = CreateDetail();
        ShowFinding(detail with { Summary = detail.Summary with { IsExploited = isExploited }, Builds = [new FindingBuild(_orders, false)] });
        var page = Render<FindingPage>(x => x.Add(p => p.TabId, "decisions"));
        page.WaitForAssertion(() => Assert.Single(page.FindAll("form")));

        await page.FindAll("form select")[0].ChangeAsync(new ChangeEventArgs { Value = "RiskAccepted" });

        Assert.Contains(expected, page.Find("form").TextContent, StringComparison.Ordinal);
        _host.Answers["decisions"] = (HttpStatusCode.OK, """{"step":"Done"}""");
        await page.FindAll("form select")[1].ChangeAsync(new ChangeEventArgs { Value = "Everywhere" });
        await page.Find("form textarea").ChangeAsync(new ChangeEventArgs { Value = "Behind a wall" });
        await page.Find("form").SubmitAsync();
        page.WaitForAssertion(() => Assert.Single(_host.Bodies));
        Assert.Equal(isExploited, JsonSerializer.Deserialize(_host.Bodies.Single(), ApiJsonContext.Default.DecisionRequest)!.IsExploited);
    }

    [Fact]
    public async Task AnOldDecisionCanBeMadeAgainWhenAttackersUseTheVulnerability()
    {
        await SignInAsync(Role.Editor);
        var detail = CreateDetail();
        ShowFinding(detail with
        {
            Summary = detail.Summary with { IsExploited = true, NeedsNewLook = true },
            Builds = [new FindingBuild(_orders, true, NeedsNewLook: true)],
            Decisions = [CreateDecision() with { IsFromBeforeAttackers = true }, CreateDecision() with { Kind = DecisionKind.RiskAccepted, State = DecisionState.Reopened, IsFromBeforeAttackers = true }],
        });

        var page = Render<FindingPage>(x => x.Add(p => p.TabId, "decisions"));

        page.WaitForAssertion(() => Assert.Contains("Look again, and decide again", page.Find(".notice").TextContent, StringComparison.Ordinal));
        Assert.Contains("Made before attackers used it", page.Markup, StringComparison.Ordinal);
        Assert.Contains("Open again, because attackers use it", page.Markup, StringComparison.Ordinal);
        Assert.Equal(2, page.FindAll("button").Count(x => x.TextContent == "Undo"));
        Assert.Contains(page.FindAll("form option"), x => x.TextContent.StartsWith("Only ", StringComparison.Ordinal));
    }

    [Fact]
    public void TheOverviewAndTheListSayWhatNeedsANewLook()
    {
        Answer("overview", CreateOverview() with { DecidedInUse = 2, NeedNewLookInUse = 1 });
        var overview = Render<OverviewPage>();
        overview.WaitForAssertion(() => Assert.Equal("vulnerabilities?use=InUse&lookAgain=true", overview.Find(".notice a").GetAttribute("href")));

        Answer("vulnerabilities?use=InUse&lookAgain=true&take=50", new FindingList { Counts = CreateCounts(), Items = [CreateFinding()], Total = 1, NeedNewLook = 1 });
        Services.GetRequiredService<NavigationManager>().NavigateTo("vulnerabilities?use=InUse&lookAgain=true");
        var list = Render<FindingsPage>();
        list.WaitForAssertion(() => Assert.Contains("1 vulnerability matches", list.Find("[role=status]").TextContent, StringComparison.Ordinal));
        Assert.True(list.FindAll("label.check").Single(x => x.TextContent.Contains("Look again (1)", StringComparison.Ordinal)).QuerySelector("input")!.HasAttribute("checked"));
    }

    [Theory]
    [InlineData(BuildKind.Cluster, 2)]
    [InlineData(BuildKind.Application, 1)]
    public async Task ADecisionCanBeAboutEachClusterWhoseNameDiffersInCase(BuildKind kind, int expected)
    {
        await SignInAsync(Role.Editor);
        var cluster = new BuildLink { Id = Guid.NewGuid(), Kind = kind, Name = "East", Version = "1", IsActive = true };
        ShowFinding(CreateDetail() with { Builds = [new FindingBuild(cluster, false), new FindingBuild(cluster with { Id = Guid.NewGuid(), Name = "east" }, false)] });

        var page = Render<FindingPage>(x => x.Add(p => p.TabId, "decisions"));

        page.WaitForAssertion(() => Assert.Equal(expected, page.FindAll("form option").Count(x => x.TextContent.StartsWith("All builds of", StringComparison.Ordinal))));
    }

    [Fact]
    public void UnknownFindingsAreNotAZero()
    {
        Answer("overview", CreateOverview() with { FindingsInUse = null, NotCheckedComponents = null }, "The vulnerabilities are not known. The API key of this host needs the permission VIEW_VULNERABILITY.");

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Equal("The vulnerabilities are not known", page.Find("h1").TextContent));
        Assert.Contains("VIEW_VULNERABILITY", page.Find("[role=alert]").TextContent, StringComparison.Ordinal);
        Assert.Contains("Components in use, not checkedNot known", page.Markup.Replace("</dt><dd>", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("reports no vulnerability", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutEnvironmentsNothingIsCalledUnused()
    {
        Answer("overview", CreateOverview() with { Environments = 0 });

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Equal("No build is in use", page.Find("h1").TextContent));
        Assert.Contains("vardhall link", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void APluginThatFailedIsShownWithTheAgeOfItsData()
    {
        IReadOnlyList<PluginStatus> plugins =
        [
            new() { Name = "Dependency-Track", Contents = [PluginContent.Builds, PluginContent.Findings], State = PluginState.Failed, Reason = "It cannot be reached.", AnsweredAt = _readAt },
            new() { Name = "Plugin container 2", Contents = [], State = PluginState.Failed },
        ];
        Answer("plugins", plugins);

        var page = Render<PluginsPage>();

        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll("tbody tr").Count));
        Assert.Contains("Failed", page.FindAll("tbody tr")[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("Builds and Vulnerabilities", page.FindAll("tbody tr")[0].TextContent, StringComparison.Ordinal);
        Assert.Contains(Services.GetRequiredService<DisplaySettings>().Format(_readAt), page.FindAll("tbody tr")[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("No data", page.FindAll("tbody tr")[1].TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAdministratorSeesWhyAPluginFails()
    {
        PluginFailure failure = new() { Source = "Invented source", Kind = PluginFailureKind.NoSecureConnection, AttemptedAt = _readAt };
        Answer<IReadOnlyList<PluginStatus>>("plugins",
        [
            new() { Name = "Dates", Contents = [], State = PluginState.Failed, Container = "Plugin container 2", Failures = [failure] },
            new() { Name = "Makers", Contents = [], State = PluginState.OldData, Container = "Plugin container 3", Failures = [failure with { Kind = PluginFailureKind.HttpStatus, HttpStatus = 503 }] },
            new() { Name = "Unreachable", Contents = [], State = PluginState.Failed, Container = "Plugin container 4", IsAnswerMissing = true },
            new() { Name = "Overlapping", Contents = [], State = PluginState.Failed, Container = "Plugin container 6", Id = "one", IsAnswerRefused = true, Failures = [failure with { Kind = PluginFailureKind.Timeout }] },
            new() { Name = "Overlapping", Contents = [], State = PluginState.Failed, Container = "Plugin container 6", Id = "two", IsAnswerRefused = true },
            new() { Name = "Fine", Contents = [], State = PluginState.Working, Container = "Plugin container 5" },
            new() { Name = "Scanner", Contents = [], State = PluginState.OldData, Container = "Plugin container 7", Failures = [failure with { Kind = PluginFailureKind.NotLoaded }] },
        ]);

        var page = Render<PluginsPage>();

        // What failed is open at first, and what only has old data is not
        page.WaitForAssertion(() => Assert.Equal(4, page.FindAll(".plugin-details").Count));
        Assert.Equal(4, page.FindAll(".plugin-details").Select(x => x.Id).Distinct().Count());
        Assert.Contains("cannot use a part", page.FindAll(".plugin-details")[2].TextContent, StringComparison.Ordinal);
        Assert.Matches("could not read Invented source.*certificate is not trusted.*no complete answer arrived.*Plugin container 2", page.FindAll(".plugin-details")[0].TextContent.ReplaceLineEndings(" "));
        Assert.Contains("Vardhall got no complete answer from the plugin", page.FindAll(".plugin-details")[1].TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("log", page.FindAll(".plugin-details")[3].TextContent, StringComparison.Ordinal);
        Assert.Equal(page.FindAll(".plugin-details")[0].Id, page.Find("button[aria-label='Details of Dates']").GetAttribute("aria-controls"));
        Assert.Equal(["true", "false", "true", "true", "true", "false"], page.FindAll("button[aria-expanded]").Select(x => x.GetAttribute("aria-expanded")));

        page.Find("button[aria-label='Details of Makers']").Click();
        Assert.Contains("Old data", page.Markup, StringComparison.Ordinal);
        Assert.Matches("could not read everything from Invented source.*no success.*503.*It can pass by itself", page.FindAll(".plugin-details")[1].TextContent.ReplaceLineEndings(" "));

        page.Find("button[aria-label='Details of Scanner']").Click();
        Assert.Matches("the program that it reads could not load Invented source.*once a day.*load it again in that program", page.FindAll(".plugin-details")[^1].TextContent.ReplaceLineEndings(" "));

        page.Find("button[aria-label='Details of Dates']").Click();
        Assert.DoesNotContain("certificate", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePageOfTheRulesShowsTheChecks()
    {
        Answer<IReadOnlyList<RuleStatus>>("rules", []);
        Answer<IReadOnlyList<OwnRuleInfo>>("rules/own", []);
        Answer<IReadOnlyList<FalseAlarmCheckStatus>>("false-alarm-checks", [new(FalseAlarmCheck.UbuntuFixed, CheckMode.On, 96, 0), new(FalseAlarmCheck.DotNetPreviews, CheckMode.Count, 0, 35) { HeldBack = 3 }]);

        var page = Render<RulesPage>();

        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll("tbody tr").Count));
        Assert.Matches("Ubuntu packages.*Takes them out of the list.*96", page.FindAll("tbody tr")[0].TextContent.ReplaceLineEndings(" "));
        Assert.Contains("3 of the probable ones are open because the answer of a plugin that can know vulnerabilities is missing", page.Markup, StringComparison.Ordinal);
        Assert.Matches("Final versions of .NET.*Only marks them.*35", page.FindAll("tbody tr")[1].TextContent.ReplaceLineEndings(" "));
        Assert.Single(page.FindAll("h1"));
    }

    [Fact]
    public void FalseAlarmsHaveAListOfTheirOwn()
    {
        Answer("vulnerabilities?use=InUse&take=50", new FindingList { Counts = CreateCounts(), Items = [CreateFinding() with { IsProbablyFalse = true }], Total = 1, FalseAlarms = 2 });
        Answer("vulnerabilities?use=InUse&falseAlarms=true&take=50", new FindingList { Counts = CreateCounts(), Items = [CreateFinding() with { IsProbablyFalse = true, IsFalseAlarm = true }], Total = 2, FalseAlarms = 2 });

        var page = Render<FindingsPage>();
        page.WaitForAssertion(() => Assert.Contains("Probably a false alarm", page.Find("tbody").TextContent, StringComparison.Ordinal));
        Assert.Equal("2 false alarms", page.Find("[role=status] a").TextContent);

        page.FindAll("label.check").Single(x => x.TextContent.Contains("False alarms", StringComparison.Ordinal)).QuerySelector("input")!.Change(true);

        page.WaitForAssertion(() => Assert.Contains("2 vulnerabilities match", page.Find("[role=status]").TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain("Probably", page.Find("tbody").TextContent, StringComparison.Ordinal);
        Assert.Contains("False alarm", page.Find("tbody").TextContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, true, false, "False alarm", "comes back by itself")]
    [InlineData(false, false, false, "Probably a false alarm", "while the exception counts", true)]
    [InlineData(true, false, false, "Probably a false alarm", "attackers use")]
    [InlineData(true, false, true, "Probably a false alarm", "the decision counts")]
    [InlineData(false, false, false, "Probably a false alarm", "A person can confirm it")]
    public void TheProofIsOnThePageOfTheVulnerability(bool isExploited, bool isFalseAlarm, bool isDecided, string title, string note, bool isCovered = false)
    {
        var build = new BuildLink { Id = Guid.NewGuid(), Kind = BuildKind.Container, Name = "shop", Version = "1", IsActive = true };
        Services.GetRequiredService<NavigationManager>().NavigateTo("vulnerability?vulnerability=CVE-2026-1&component=quill");
        Answer("vulnerability?vulnerability=CVE-2026-1&component=quill", new FindingDetail
        {
            Summary = CreateFinding() with { IsExploited = isExploited, IsProbablyFalse = true, IsFalseAlarm = isFalseAlarm },
            OtherNames = [],
            Containers = [],
            Applications = [],
            Bundles = [],
            Usage = [],
            Sources = [],
            NewestBuilds = [],
            Builds = [new FindingBuild(build, isDecided, isFalseAlarm, isCovered)],
            Evidence = [new(FalseAlarmCheck.UbuntuFixed, "Canonical fixed it in version 1.", "https://example.com/fix", "Makers")],
        });

        var page = Render<FindingPage>();

        page.WaitForAssertion(() => Assert.Contains("Canonical fixed it in version 1.", page.Markup, StringComparison.Ordinal));
        var card = page.FindAll("section.card").Single(x => x.TextContent.Contains("Canonical", StringComparison.Ordinal));
        Assert.Equal(title, card.QuerySelector("h2")!.TextContent.Trim());
        Assert.Contains(note, card.TextContent, StringComparison.Ordinal);
        Assert.Contains("version 1. What the maker says", string.Join(' ', card.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), StringComparison.Ordinal);
        Assert.Equal("https://example.com/fix", card.QuerySelector("a")!.GetAttribute("href"));
    }

    [Theory]
    [InlineData(true, false, "It is not in the list of the open ones while the exception counts.")]
    [InlineData(true, true, "It is not open in any build.")]
    [InlineData(false, false, "It stays open where the exception does not count")]
    public void ThePageOfTheVulnerabilitySaysWhereAnExceptionCovers(bool isCovered, bool hasDecision, string note)
    {
        var build = new BuildLink { Id = Guid.NewGuid(), Kind = BuildKind.Container, Name = "shop", Version = "1", IsActive = true };
        Services.GetRequiredService<NavigationManager>().NavigateTo("vulnerability?vulnerability=CVE-2026-1&component=quill");
        Answer("vulnerability?vulnerability=CVE-2026-1&component=quill", new FindingDetail
        {
            Summary = CreateFinding() with { IsProbablyFalse = true, Exceptions = [new("quill", "1", "Quill 1", ExceptionCause.NoReplacement, new DateOnly(2026, 7, 1))] },
            OtherNames = [],
            Containers = [],
            Applications = [],
            Bundles = [],
            Usage = [],
            Sources = [],
            NewestBuilds = [],
            Builds = [new FindingBuild(build, false, IsCovered: isCovered), .. hasDecision ? [new FindingBuild(build, true)] : Array.Empty<FindingBuild>()],
            Evidence = [new(FalseAlarmCheck.UbuntuFixed, "Canonical fixed it in version 1.", null, "Makers")],
        });

        var page = Render<FindingPage>();

        page.WaitForAssertion(() => Assert.Contains(note, page.Markup, StringComparison.Ordinal));
        Assert.Equal(!isCovered, page.Markup.Contains("A person can confirm it", StringComparison.Ordinal));
    }

    [Fact]
    public void ThePageOfAVulnerabilityNamesTheOtherOnesAndWhatWasReplaced()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo("vulnerability?vulnerability=CVE-2026-1&component=quill");
        Answer("vulnerability?vulnerability=CVE-2026-1&component=quill", CreateDetail() with { IsKeptOpen = true, OtherVulnerabilities = ["CVE-2026-2", "CVE-2026-3"], Decisions = [CreateDecision() with { State = DecisionState.Replaced }] });

        var page = Render<FindingPage>();

        page.WaitForAssertion(() => Assert.Contains("Named together with CVE-2026-2, CVE-2026-3 in a source. A decision here counts only for CVE-2026-1", page.Markup, StringComparison.Ordinal));
        Assert.Contains("Replaced by a newer one", page.Markup, StringComparison.Ordinal);
        Assert.Contains("Only a decision closes it", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void TheNewestBuildsOfAVulnerabilityHaveTheirStates()
    {
        var build = new BuildLink { Id = Guid.NewGuid(), Kind = BuildKind.Container, Name = "shop", Version = "2", IsActive = true };
        Services.GetRequiredService<NavigationManager>().NavigateTo("vulnerability/newest?vulnerability=CVE-2026-1&component=quill");
        Answer("vulnerability?vulnerability=CVE-2026-1&component=quill", new FindingDetail
        {
            Summary = CreateFinding(),
            OtherNames = [],
            Containers = [],
            Applications = [],
            Bundles = [],
            Usage = [],
            Sources = [],
            NewestBuilds = [new() { Name = "shop", Kind = BuildKind.Container, Build = build, IsAffected = true }, new() { Name = "desk", Kind = BuildKind.Container, IsAffected = false, IsFalseAlarm = true }],
            Builds = [new FindingBuild(build, false, false, IsCovered: true)],
        });

        var page = Render<FindingPage>(x => x.Add(p => p.TabId, "newest"));

        page.WaitForAssertion(() => Assert.Equal([true, false], page.FindAll("tbody tr").Select(x => x.TextContent.Contains("Covered by an exception", StringComparison.Ordinal))));
        Assert.Equal([false, true], page.FindAll("tbody tr").Select(x => x.TextContent.Contains("False alarm", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheNewestBuildSaysThatItIsAFalseAlarmThere(bool isFalseAlarm)
    {
        var table = Render<NewestTable>(x => x.Add(p => p.IsVulnerability, true).Add(p => p.Items, [new NewestBuild { Name = "shop", Kind = BuildKind.Container, IsAffected = false, IsFalseAlarm = isFalseAlarm }]));

        Assert.Equal(isFalseAlarm, table.Find("tbody").TextContent.Contains("False alarm", StringComparison.Ordinal));
    }

    [Fact]
    public void AFailureSaysThatNothingIsKnown()
    {
        _host.Answers["overview"] = (HttpStatusCode.ServiceUnavailable, """{"reason":"Dependency-Track cannot be reached."}""");
        var page = Render<OverviewPage>();
        page.WaitForAssertion(() => Assert.Contains("Dependency-Track cannot be reached.", page.Find("[role=alert]").TextContent, StringComparison.Ordinal));
        Assert.Contains("does not mean that nothing was found", page.Find("[role=alert]").TextContent, StringComparison.Ordinal);
        Assert.Null(Services.GetRequiredService<HubApi>().ReadAt);

        Answer("overview", CreateOverview());
        page.Find("[role=alert] button").Click();

        page.WaitForAssertion(() => Assert.Equal("0 vulnerabilities in use", page.Find("h1").TextContent));
        Assert.Empty(page.FindAll("[role=alert]"));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "<html></html>")]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.BadGateway, "<html></html>")]
    public void AnAnswerThatIsNotFromTheHostIsAFailure(HttpStatusCode status, string body)
    {
        _host.Answers["overview"] = (status, body);

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Contains("This page has no data", page.Find("[role=alert]").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void HtmlInANameIsShownAsText()
    {
        const string Name = "<img src=x onerror=alert(1)>";
        var environment = new UsageRow { Environment = Name, Applications = [_orders with { Name = Name }], Containers = [] };
        Answer("vulnerability?vulnerability=CVE-2026-1&component=x", CreateDetail() with
        {
            Summary = CreateFinding() with { ComponentName = Name, Title = Name },
            Description = Name,
            Usage = [environment],
        });
        Go("vulnerability?vulnerability=CVE-2026-1&component=x");

        var page = Render<FindingPage>();

        page.WaitForAssertion(() => Assert.Contains($"{Name} 12.0.1", page.Find(".head").TextContent, StringComparison.Ordinal));
        Assert.Empty(page.FindAll("img"));
        Assert.Equal(Name, page.Find(".description").TextContent);

        page.Render(x => x.Add(p => p.TabId, "usage"));

        Assert.Empty(page.FindAll("img"));
        Assert.Equal($"environment?name={Uri.EscapeDataString(Name)}", page.Find("tbody th a").GetAttribute("href"));
    }

    [Fact]
    public void ABuildWithoutAnSbomIsMarkedAndHasNoLink()
    {
        Answer("overview", CreateOverview() with { MissingTotal = 101, Missing = [new MissingBuild { Build = _orders with { Id = null, IsActive = false }, Bundles = [], Environments = ["test"] }] });

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Contains("No SBOM", page.Find("tbody th").TextContent, StringComparison.Ordinal));
        Assert.Empty(page.FindAll("tbody th a"));
        Assert.Contains("only the first 1 of 101", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEnvironmentWithoutAnyKnownBuildHasNoNumberOfFindings()
    {
        Answer("environments", (IReadOnlyList<EnvironmentSummary>)[new EnvironmentSummary { Name = "test", Applications = [], Containers = 0, Findings = null, Missing = 2, UncheckedComponents = null }]);

        var page = Render<EnvironmentsPage>();

        page.WaitForAssertion(() => Assert.Equal("2 builds without an SBOM", page.Find("tbody .badge").TextContent));
        Assert.Equal("Not known", page.Find("tbody .big").TextContent);
    }

    [Fact]
    public void AnEmptySearchAsksNothing()
    {
        Go("search");

        var page = Render<SearchPage>();
        Assert.False(page.Find("input").HasAttribute("aria-invalid"));
        Assert.False(page.Find("input").HasAttribute("aria-describedby"));
        page.Find("input").Input("ab");
        page.Find("form").Submit();

        Assert.Empty(_host.Paths);
        var problem = page.Find("[role=alert]");
        Assert.Contains("at least 3", problem.TextContent, StringComparison.Ordinal);
        Assert.Equal(problem.Id, page.Find("input").GetAttribute("aria-describedby"));
        Assert.Equal("true", page.Find("input").GetAttribute("aria-invalid"));

        // The message is about the text that was there
        Answer("search?q=quill", new SearchResult { Query = "quill", Components = [], Builds = [] });
        Go("search?q=quill");
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[role=alert]")));
        Assert.False(page.Find("input").HasAttribute("aria-invalid"));
    }

    [Fact]
    public void AnOldAddressOfTheSearchStillWorks()
    {
        Assert.Equal(["/components", "/search"], typeof(SearchPage).GetCustomAttributes(typeof(RouteAttribute), inherit: false).Cast<RouteAttribute>().Select(x => x.Template).Order(StringComparer.Ordinal));
        Go("components?q=quill");

        var layout = Render<MainLayout>();

        layout.WaitForAssertion(() => Assert.Equal(["Overview", "Search"], layout.FindAll(".crumbs li").Select(x => x.TextContent.Trim())));
        // A link would lose what was searched
        Assert.Equal([""], layout.FindAll(".crumbs a").Select(x => x.GetAttribute("href")));
    }

    [Theory]
    [InlineData("products")]
    [InlineData("applications")]
    public async Task ThePathDoesNotLinkToThePageItself(string address)
    {
        await SignInAsync(Role.Viewer);
        Go(address);

        var layout = Render<MainLayout>();

        layout.WaitForAssertion(() => Assert.Equal(["Overview", "Applications"], layout.FindAll(".crumbs li").Select(x => x.TextContent.Trim())));
        Assert.Equal([""], layout.FindAll(".crumbs a").Select(x => x.GetAttribute("href")));
        Assert.Equal("applications", layout.Find("#menu [aria-current=page]").GetAttribute("href"));
    }

    [Fact]
    public void EverySearchSaysWhatItFound()
    {
        Answer("search?q=quill", new SearchResult { Query = "quill", Components = [], Builds = [] });
        Answer("search?q=CVE-2026-1", new SearchResult { Query = "CVE-2026-1", Components = [], Builds = [], Vulnerability = new VulnerabilityHit { IsKnown = true, Names = [], Usage = [CreateUsage("test")], Unused = [], ObsoleteBuilds = 0 } });
        Go("search?q=quill");
        var page = Render<SearchPage>();
        page.WaitForAssertion(() => Assert.Equal("0 components and 0 builds found for quill.", page.Find(".unseen[role=status]").TextContent));

        Go("search?q=CVE-2026-1");

        page.WaitForAssertion(() => Assert.Equal("CVE-2026-1 is in 1 environment.", page.Find(".unseen[role=status]").TextContent));
    }

    [Fact]
    public void ASearchGoesToItsOwnAddress()
    {
        Answer("search?q=a%26b%20c", new SearchResult { Query = "a&b c", Components = [], Builds = [] });
        Go("search");
        var page = Render<SearchPage>();

        page.Find("input").Input(" a&b c ");
        page.Find("form").Submit();

        Assert.EndsWith("search?q=a%26b%20c", Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
        page.WaitForAssertion(() => Assert.Contains("No active build lists a component with \"a&b c\"", page.Find(".empty").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void AnotherVersionOfAComponentCanBeChosen()
    {
        Answer("search?q=quill", new SearchResult
        {
            Query = "quill",
            Builds = [],
            Components =
            [
                new ComponentHit
                {
                    Name = "Quill",
                    Type = "nuget",
                    Versions =
                    [
                        new ComponentVersion { Version = "1.0", Vulnerabilities = ["CVE-2026-1"], Rating = new Rating(Severity.Critical, 9.8), Usage = [new UsageRow { Environment = "test", Applications = [_orders], Containers = [] }], Unused = [] },
                        new ComponentVersion { Version = "2.0", Vulnerabilities = null, Usage = [], Unused = [_orders] },
                    ],
                },
            ],
        });
        Go("search?q=quill");
        var page = Render<SearchPage>();
        page.WaitForAssertion(() => Assert.Contains("1 environment", page.Find(".summary").TextContent, StringComparison.Ordinal));

        page.FindAll(".segments button")[1].Click();

        Assert.Equal("true", page.FindAll(".segments button")[1].GetAttribute("aria-pressed"));
        Assert.Contains("The vulnerabilities are not known", page.Find(".summary").TextContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "Below are only those with exactly this name.")]
    [InlineData(false, "or the start of a package URL")]
    public void ASearchWithTooManyResultsSaysWhatIsShown(bool hasExact, string expected)
    {
        var hit = new ComponentHit { Name = "openssl", Type = "deb", Versions = [new ComponentVersion { Version = "3.0", Vulnerabilities = [], Usage = [], Unused = [_orders] }] };
        Answer("search?q=openssl", new SearchResult { Query = "openssl", Builds = [], Components = hasExact ? [hit] : [], TooMany = 5001 });
        Go("search?q=openssl");

        var page = Render<SearchPage>();

        page.WaitForAssertion(() => Assert.Contains(expected, page.Find(".notice").TextContent, StringComparison.Ordinal));
        Assert.Equal(hasExact ? 1 : 0, page.FindComponents<ComponentCard>().Count);
        Assert.Contains("Too many components match openssl.", page.Find("[role=status]").TextContent, StringComparison.Ordinal);
    }

    /// <summary>A server runs, also when nobody linked it.</summary>
    [Fact]
    public void TheListOfWhatIsInUseSaysThatVmsAreThere()
    {
        Answer("vulnerabilities?use=InUse&take=50", new FindingList { Counts = CreateCounts(), Items = [CreateFinding()], Total = 1 });
        Go("vulnerabilities?use=InUse");

        var page = Render<FindingsPage>();

        page.WaitForAssertion(() => Assert.Contains("In builds that an environment uses, and in VMs that send their packages.", page.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public void AnUnknownVulnerabilityIsNotCalledSafe()
    {
        Answer("search?q=CVE-2026-404", new SearchResult { Query = "CVE-2026-404", Components = [], Builds = [], Vulnerability = new VulnerabilityHit { IsKnown = false, Names = [], Usage = [], Unused = [], ObsoleteBuilds = 0 } });
        Go("search?q=CVE-2026-404");

        var page = Render<SearchPage>();

        page.WaitForAssertion(() => Assert.Contains("does not mean that nothing is affected", page.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public void TheFiltersOfTheFindingsAreInTheAddress()
    {
        Answer("vulnerabilities?use=InUse&environment=a%2Fb&take=50", new FindingList { Counts = CreateCounts(), Items = [CreateFinding()], Total = 1 });
        Answer("vulnerabilities?use=Newest&environment=a%2Fb&take=50", new FindingList { Counts = CreateCounts(), Items = [], Total = 0 });
        Go("vulnerabilities?environment=a%2Fb");
        var page = Render<FindingsPage>();
        page.WaitForAssertion(() => Assert.Single(page.FindAll("tbody tr")));

        page.FindAll(".segments button")[1].Click();

        Assert.EndsWith("vulnerabilities?use=Newest&environment=a%2Fb", Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
        page.WaitForAssertion(() => Assert.Contains("nothing that matches", page.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public void TheListIsShownByComponent()
    {
        Answer("vulnerabilities?use=InUse&take=50", new FindingList { Counts = CreateCounts(), Items = [CreateFinding()], Total = 1 });
        Answer("vulnerabilities?use=InUse&byComponent=true&take=1000", new FindingList
        {
            Counts = CreateCounts(),
            Items = [],
            Total = 40,
            Components = [new() { Component = "pkg:nuget/Ink@1.0", Name = "Ink", Version = "1.0", Vulnerabilities = 40, Urgent = 3, Exploited = 1, Worst = new Rating(Severity.High, 7.5), Environments = 12, Products = [] }],
            TotalComponents = 2,
        });
        Go("vulnerabilities");
        var page = Render<FindingsPage>();
        page.WaitForAssertion(() => Assert.Single(page.FindAll("tbody tr")));

        page.Find("[aria-label='One line for each'] button:last-child").Click();

        page.WaitForAssertion(() => Assert.Contains("Urgent: 3, used by attackers: 1", page.Find("tbody tr").TextContent, StringComparison.Ordinal));
        Assert.Equal("vulnerabilities?use=InUse&component=pkg%3Anuget%2FInk%401.0", page.Find("tbody th a").GetAttribute("href"));
        Assert.Contains("only the first 1 of 2 components", page.Markup, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Role.Editor, true)]
    [InlineData(Role.Viewer, false)]
    public async Task SeveralAreChosenAndDecidedTogether(Role role, bool canDecide)
    {
        await SignInAsync(role);
        const string Address = "vulnerabilities?use=InUse&component=pkg%3Anuget%2FNewtonsoft.Json%4012.0.1";
        Answer($"{Address}&take=50", new FindingList
        {
            Counts = CreateCounts(),
            Items = [CreateFinding() with { Vulnerability = "CVE-2026-3", IsExploited = true }, CreateFinding(), CreateFinding() with { Vulnerability = "CVE-2026-2" }],
            Total = 3,
            Builds = [new(_orders, [])],
        });
        _host.Answers["decisions/several"] = (HttpStatusCode.OK, """{"step":"Done"}""");
        Go(Address);
        var page = Render<FindingsPage>();
        page.WaitForAssertion(() => Assert.Equal(3, page.FindAll("tbody tr").Count));
        // What attackers use cannot be chosen
        Assert.Equal(canDecide ? 2 : 0, page.FindAll("tbody input[type=checkbox]").Count);
        if (!canDecide)
        {
            Assert.DoesNotContain("Decide about several", page.Markup, StringComparison.Ordinal);
            return;
        }

        await page.FindAll("button").Single(x => x.TextContent == "Choose all that are shown").ClickAsync(new());
        page.FindAll("form select")[1].Change("Everywhere");
        page.Find("form textarea").Change("Never called");
        await page.Find("form").SubmitAsync();

        page.WaitForAssertion(() => Assert.Contains("The decision counts now for 2 vulnerabilities.", page.Markup, StringComparison.Ordinal));
        var sent = JsonSerializer.Deserialize(_host.Bodies.Single(), ApiJsonContext.Default.SeveralDecisionsRequest)!;
        Assert.Equal(["CVE-2026-1", "CVE-2026-2"], sent.Vulnerabilities!);
        Assert.Equal(("pkg:nuget/Newtonsoft.Json@12.0.1", DecisionScope.Everywhere, "Never called"), (sent.Component, sent.Scope, sent.Reason));
        // The same ones can still be in the list, for example when it counts for one build. Nobody chose them for the next decision
        Assert.Empty(page.FindAll("form"));
        Assert.DoesNotContain(page.FindAll("tbody input"), x => x.HasAttribute("checked"));
    }

    [Fact]
    public async Task WhatAttackersUsedBeforeIsShownAndCannotBeChosen()
    {
        await SignInAsync(Role.Editor);
        Answer($"{OneComponent}&take=50", new FindingList { Counts = CreateCounts(), Items = [CreateFinding() with { WasExploited = true }], Total = 1 });
        Go(OneComponent);

        var page = Render<FindingsPage>();

        page.WaitForAssertion(() => Assert.Contains("Used by attackers before", page.Find("tbody").TextContent, StringComparison.Ordinal));
        Assert.Empty(page.FindAll("tbody input"));
    }

    [Fact]
    public async Task AChoiceNeverMovesToAnotherList()
    {
        var page = await ShowComponentAsync();
        await page.FindAll("tbody input")[0].ChangeAsync(new ChangeEventArgs { Value = true });
        Assert.Contains("Decide about 1 vulnerability", page.Find("form").TextContent, StringComparison.Ordinal);
        Answer($"{OneUrgent}&take=50", CreateComponentList());
        _host.Gate = new TaskCompletionSource();

        Go($"{OneUrgent}");
        // The old list is still there, and somebody uses it
        await page.FindAll("tbody input")[0].ChangeAsync(new ChangeEventArgs { Value = false });
        _host.Gate.SetResult();

        page.WaitForAssertion(() => Assert.Equal("true", page.FindAll(".filters input")[0].HasAttribute("checked") ? "true" : "false"));
        page.WaitForAssertion(() => Assert.Equal("false", page.Find(".kept-content").GetAttribute("aria-busy")));
        Assert.Empty(page.FindAll("form"));
        Assert.DoesNotContain(page.FindAll("tbody input"), x => x.HasAttribute("checked"));
    }

    [Fact]
    public async Task ABuildIsOfferedOnlyWhenItHasAllTheChosenOnes()
    {
        var second = _orders with { Id = Guid.NewGuid(), Version = "5.0" };
        var page = await ShowComponentAsync(new ComponentBuild(_orders, ["CVE-2026-2"]), new ComponentBuild(second, []), new ComponentBuild(_orders with { Id = Guid.NewGuid(), Name = "Billing" }, ["CVE-2026-2"]));

        await page.FindAll("tbody input")[1].ChangeAsync(new ChangeEventArgs { Value = true });

        Assert.Equal(["Choose", "Only Orders 5.0", "All builds of Orders (application), later ones too", "Everywhere"], page.FindAll("form select")[1].QuerySelectorAll("option").Select(x => x.TextContent.Trim()));
    }

    [Fact]
    public async Task WhatIsNotOfferedAnyMoreIsNotDecided()
    {
        var second = _orders with { Id = Guid.NewGuid(), Version = "5.0" };
        var page = await ShowComponentAsync(new ComponentBuild(_orders, ["CVE-2026-2"]), new ComponentBuild(second, []));
        await page.FindAll("tbody input")[0].ChangeAsync(new ChangeEventArgs { Value = true });
        await page.FindAll("form select")[1].ChangeAsync(new ChangeEventArgs { Value = $"Build {_orders.Id}" });

        // Only the second build has both
        await page.FindAll("tbody input")[1].ChangeAsync(new ChangeEventArgs { Value = true });
        await page.Find("form textarea").ChangeAsync(new ChangeEventArgs { Value = "Never called" });
        await page.Find("form").SubmitAsync();

        Assert.Empty(_host.Bodies);
        Assert.Contains("Choose for what the decision counts.", page.Markup, StringComparison.Ordinal);

        // More are offered, and the choice stays with its build
        await page.FindAll("form select")[1].ChangeAsync(new ChangeEventArgs { Value = $"Build {second.Id}" });
        await page.FindAll("tbody input")[1].ChangeAsync(new ChangeEventArgs { Value = false });
        Assert.Equal("Only Orders 5.0", page.FindAll("form option").Single(x => x.GetAttribute("value") == page.FindAll("form select")[1].GetAttribute("value")).TextContent);
    }

    [Fact]
    public async Task NothingIsDecidedWhenTheChoiceChangedWhileTheListIsRead()
    {
        var page = await ShowComponentAsync();
        await page.FindAll("button").Single(x => x.TextContent == "Choose all that are shown").ClickAsync(new());
        await page.FindAll("form select")[1].ChangeAsync(new ChangeEventArgs { Value = "Everywhere" });
        await page.Find("form textarea").ChangeAsync(new ChangeEventArgs { Value = "Never called" });
        _host.Gate = new TaskCompletionSource();
        Answer($"{OneUrgent}&take=50", CreateComponentList());
        Go(OneUrgent);

        await page.Find("form").SubmitAsync();

        Assert.Contains("The choice changed while the list was read", page.Markup, StringComparison.Ordinal);
        Assert.Empty(_host.Bodies);
        _host.Gate.SetResult();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADecisionIsSentOnceAndCanBeSentAgainAfterAFailure(bool isSeveral)
    {
        IRenderedComponent<IComponent> page;
        if (isSeveral)
        {
            var list = await ShowComponentAsync();
            await list.FindAll("tbody input")[0].ChangeAsync(new ChangeEventArgs { Value = true });
            page = list;
        }
        else
        {
            await SignInAsync(Role.Editor);
            ShowFinding(CreateDetail() with { Builds = [new FindingBuild(_orders, false)] });
            page = Render<FindingPage>(x => x.Add(p => p.TabId, "decisions"));
            page.WaitForAssertion(() => Assert.Single(page.FindAll("form")));
        }

        _host.Answers[isSeveral ? "decisions/several" : "decisions"] = (HttpStatusCode.Conflict, """{"reason":"Somebody was faster."}""");
        await page.FindAll("form select")[1].ChangeAsync(new ChangeEventArgs { Value = "Everywhere" });
        await page.Find("form textarea").ChangeAsync(new ChangeEventArgs { Value = "Never called" });
        _host.Gate = new TaskCompletionSource();

        var sending = page.Find("form").SubmitAsync();

        page.WaitForAssertion(() => Assert.True(page.Find("form button[type=submit]").HasAttribute("disabled")));
        _host.Gate.SetResult();
        await sending;
        page.WaitForAssertion(() => Assert.Contains("Somebody was faster.", page.Markup, StringComparison.Ordinal));
        page.WaitForAssertion(() => Assert.False(page.Find("form button[type=submit]").HasAttribute("disabled")));
    }

    private const string OneComponent = "vulnerabilities?use=InUse&component=pkg%3Anuget%2FNewtonsoft.Json%4012.0.1";
    private const string OneUrgent = "vulnerabilities?use=InUse&urgent=true&component=pkg%3Anuget%2FNewtonsoft.Json%4012.0.1";

    private static FindingList CreateComponentList(params ComponentBuild[] builds) => new() { Counts = CreateCounts(), Items = [CreateFinding(), CreateFinding() with { Vulnerability = "CVE-2026-2" }], Total = 2, Builds = builds };

    private async Task<IRenderedComponent<FindingsPage>> ShowComponentAsync(params ComponentBuild[] builds)
    {
        await SignInAsync(Role.Editor);
        Answer($"{OneComponent}&take=50", CreateComponentList(builds));
        Go(OneComponent);
        var page = Render<FindingsPage>();
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll("tbody input").Count));
        return page;
    }

    [Fact]
    public void MoreFindingsAreAskedForWhenTheListIsCut()
    {
        Answer("vulnerabilities?use=InUse&take=50", new FindingList { Counts = CreateCounts(), Items = [CreateFinding()], Total = 2 });
        Answer("vulnerabilities?use=InUse&take=100", new FindingList { Counts = CreateCounts(), Items = [CreateFinding(), CreateFinding() with { Vulnerability = "CVE-2026-2" }], Total = 2 });
        Go("vulnerabilities");
        var page = Render<FindingsPage>();
        page.WaitForAssertion(() => Assert.Contains("Showing 1 of 2", page.Find(".more").TextContent, StringComparison.Ordinal));

        page.Find(".more button").Click();

        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll("tbody tr").Count));
        Assert.Empty(page.FindAll(".more"));
    }

    [Theory]
    [InlineData(true, 0, true, "For 2 environments, nobody repeated in time what runs there")]
    [InlineData(false, 1, false, "For 1 environment, nobody knows how old the data are")]
    public void TheOverviewSaysWhereSomethingElseCanRun(bool isOver, int unknown, bool isNamed, string expected)
    {
        Answer("overview", CreateOverview() with { OverEnvironments = isOver ? ["north", "south"] : [], EnvironmentsOfUnknownAge = unknown });

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Contains(expected, Normalize(page.Find(".notice").TextContent), StringComparison.Ordinal));
        Assert.Equal(isNamed, page.Markup.Contains("north, south", StringComparison.Ordinal));
        Assert.Single(page.FindAll(".notice"));
    }

    [Fact]
    public void TheOverviewSaysWhatEndsSoon()
    {
        var next = _readAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        Answer("overview", CreateOverview() with { EndingEnvironments = ["north"], EndingBuilds = 1200, OverBuilds = 1, NextEnd = _readAt });

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Equal($"What ends soon: The reports of 1 environment: north. 1,200 builds. The time of 1 build is over. The next one ends {next}.", Normalize(page.Find(".notice").TextContent)));
        Assert.Equal("expiry", page.Find(".notice a").GetAttribute("href"));
    }

    [Theory]
    [InlineData(Role.Viewer)]
    [InlineData(Role.Editor)]
    [InlineData(Role.Administrator)]
    public async Task OnlyAnAdministratorCanTurnOffTheExpiry(Role role)
    {
        await SignInAsync(role);
        Answer("expiry", CreateExpiry());

        var page = Render<LimitsPage>();

        page.WaitForAssertion(() => Assert.Contains("nothing else changes", page.Markup, StringComparison.Ordinal));
        page.WaitForAssertion(() => Assert.Equal(role == Role.Administrator ? ["Off", "Only count", "On"] : (string[])[], page.FindAll(".segments button").Select(x => x.TextContent)));
    }

    [Fact]
    public async Task TheExpiryShowsWhatEndsAndWhatStaysBecauseOfADoubt()
    {
        await SignInAsync(Role.Administrator);
        var build = new BuildLink { Id = Guid.NewGuid(), Kind = BuildKind.Bundle, Name = "contoso-suite", Version = "7.1" };
        Answer("expiry", CreateExpiry() with { Reports = [CreateReport(EndState.Over), CreateReport(EndState.Soon)], Builds = [new(build, _readAt, EndState.Over)], Kept = [new(build with { Version = "7.0" }, "Nothing says it.")] });

        var page = Render<ExpiryPage>();

        page.WaitForAssertion(() => Assert.Equal(3, page.FindAll("table").Count));
        Assert.Equal(["Over", "Ends soon", "Over"], page.FindAll("td .badge").Select(x => x.TextContent));
        Assert.Contains("Nothing says it.", page.FindAll("table")[2].TextContent, StringComparison.Ordinal);
        Assert.Equal("Only count", page.Find(".summary b").TextContent);
        Assert.Equal("limits", page.Find(".summary a").GetAttribute("href"));
    }

    [Fact]
    public async Task TheExpiryIsTurnedOffInOneStep()
    {
        await SignInAsync(Role.Administrator);
        Answer("expiry", CreateExpiry());
        _host.Answers["PUT expiry"] = (HttpStatusCode.NoContent, "");
        var page = Render<LimitsPage>();
        page.WaitForElement(".segments button");

        Answer("expiry", CreateExpiry() with { Mode = CheckMode.Off });
        await page.FindAll(".segments button")[0].ClickAsync(new());

        page.WaitForAssertion(() => Assert.Contains("The pages do not say what ends.", page.Markup, StringComparison.Ordinal));
        var expiry = Render<ExpiryPage>();
        expiry.WaitForAssertion(() => Assert.Contains("The pages do not say what ends.", expiry.Markup, StringComparison.Ordinal));
        Assert.Empty(expiry.FindAll("table"));
        Assert.Equal("""{"mode":"Off"}""", Assert.Single(_host.Bodies));
    }

    /// <summary>What is over becomes inactive at once, so a click alone is not enough.</summary>
    [Fact]
    public async Task TheExpiryIsTurnedOnInTwoSteps()
    {
        await SignInAsync(Role.Administrator);
        var build = new BuildLink { Id = Guid.NewGuid(), Kind = BuildKind.Bundle, Name = "contoso-suite", Version = "7.1" };
        Answer("expiry", CreateExpiry() with { Reports = [CreateReport(EndState.Soon)], Builds = [new(build, _readAt, EndState.Over), new(build with { Version = "7.2" }, _readAt, EndState.Soon)] });
        _host.Answers["PUT expiry"] = (HttpStatusCode.NoContent, "");
        var page = Render<LimitsPage>();
        page.WaitForElement(".segments button");

        await page.FindAll(".segments button")[2].ClickAsync(new());
        Assert.Contains("1 build on the page \"Expiry\" is over and becomes inactive now", Normalize(page.Find("[role=alert]").TextContent), StringComparison.Ordinal);
        await page.FindAll("[role=alert] button")[1].ClickAsync(new());
        Assert.Empty(page.FindAll("[role=alert]"));
        Assert.Empty(_host.Bodies);

        await page.FindAll(".segments button")[2].ClickAsync(new());
        Answer("expiry", CreateExpiry() with { Mode = CheckMode.On });
        await page.FindAll("[role=alert] button")[0].ClickAsync(new());

        page.WaitForAssertion(() => Assert.Contains("What is over becomes inactive within an hour.", page.Markup, StringComparison.Ordinal));
        Assert.Equal("""{"mode":"On"}""", Assert.Single(_host.Bodies));
    }

    private static ExpiryInfo CreateExpiry() => new() { Mode = CheckMode.Count, HasStarted = true, Reports = [], Builds = [], Kept = [] };

    private static VmSummary CreateVm() => new() { Build = _vm, Environments = ["test"], System = new VmSystem("ubuntu", "24.04", SupportState.Supported, new DateOnly(2029, 5, 31)), Urgent = 3, SbomFrom = _readAt };

    private static BuildDetail CreateVmPage() => new()
    {
        Build = _vm,
        IsLatest = true,
        Lines = [],
        IsClosed = false,
        Environments = ["test"],
        Contents = [],
        Bundles = [],
        Related = [],
        Components = [],
        Vm = new VmDetail
        {
            System = CreateVm().System,
            SbomFrom = _readAt,
            Applications = [],
            Containers = [new EnvironmentBuild { Build = _orders with { Kind = BuildKind.Container, Name = "registry.example.com/shop" }, Findings = 1 }],
            Bundles = [],
            Missing = [],
            Reports = [],
        },
    };

    private static EnvironmentDetail CreateEnvironment(params VmSummary[] vms) => new() { Name = "test", Applications = [], Containers = [], Vms = vms, Findings = 0, Missing = [], Bundles = [], NotCheckedComponents = 0, NotIdentifiedComponents = 0 };

    /// <summary>The first one of a table, without the time of the day.</summary>
    private static IEnumerable<string> GetRow(IRenderedComponent<IComponent> page) =>
        page.Find("tbody tr").Children.Select(x => string.Join(' ', Normalize(x.TextContent).Split(' ').Where(w => !w.Contains(':', StringComparison.Ordinal))));

    private static ReportedItem CreateReport(EndState state) => new("test", "containers/registry.example/shop/1.0", null, _readAt, state, _readAt, "Key a");

    [Fact]
    public void TheOverviewSaysHowMuchIsUrgent()
    {
        Answer("overview", CreateOverview() with { FindingsInUse = 1200, UrgentInUse = 24, WithoutLikelihoodInUse = 3, CanBeMore = true, NotCheckedComponents = 7, NotIdentifiedComponents = null });

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Equal("24 are urgent. For 3 others, that is not known. Counted only in builds that an environment uses. Not everything in use was looked at by every source, so there can be more.", Normalize(page.Find(".head p").TextContent)));
        Assert.Equal("vulnerabilities?use=InUse&urgent=true", page.Find(".head a").GetAttribute("href"));
        // Only a number with something behind it is a link
        Assert.Equal(["0", "0", "7", "Not known"], page.FindAll(".tiles dd").Select(x => x.TextContent.Trim()));
        Assert.Empty(page.FindAll(".tiles a"));
    }

    [Fact]
    public void AnUnknownNumberOfUrgentOnesIsNotZero()
    {
        Answer("overview", CreateOverview() with { FindingsInUse = null, UrgentInUse = null });

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Equal("The vulnerabilities are not known", page.Find("h1").TextContent));
        Assert.DoesNotContain("urgent", page.Find(".head").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void TheNumbersOfTheOverviewLeadToTheirLists()
    {
        Answer("overview", CreateOverview() with { EmptyEntries = ["shop 1.0"], MissingTotal = 1, Missing = [new MissingBuild { Build = _orders with { Id = null }, Bundles = [], Environments = [] }] });

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Equal(["#missing", "#failed"], page.FindAll(".tiles a").Select(x => x.GetAttribute("href"))));
        Assert.Contains("shop 1.0", page.Find("#failed").TextContent, StringComparison.Ordinal);
        Assert.Single(page.FindAll("#missing tbody tr"));

        // The next Tab goes on from there
        foreach (var (link, target) in new[] { (0, "#missing"), (1, "#failed") })
        {
            page.FindAll(".tiles a")[link].Click();
            var focused = Assert.IsType<ElementReference>(JSInterop.Invocations["Blazor._internal.domWrapper.focus"][link].Arguments[0]);
            Assert.Equal(page.Find(target).GetAttribute("blazor:elementReference"), focused.Id);
        }

        Assert.All(page.FindAll("#missing, #failed"), x => Assert.Equal("-1", x.GetAttribute("tabindex")));
    }

    [Fact]
    public void TheOverviewShowsWhatLosesItsSupport()
    {
        Answer("overview", CreateOverview());
        Answer("support?use=InUse&toFix=true&take=1", new SupportList { Counts = new Dictionary<SupportState, int> { [SupportState.Ended] = 0, [SupportState.EndsSoon] = 3, [SupportState.NotKnown] = 5, [SupportState.Supported] = 9 }, Items = [], Total = 5, NotCovered = 40, FromDistribution = 0, Tolerated = 4 }, "A plugin has not answered.");

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Equal(["Ended0", "Ends in 90 days3", "Not known5", "Tolerated4"], page.FindAll(".side-column .facts")[0].QuerySelectorAll(".fact").Select(x => Normalize(x.TextContent))));
        // Behind a zero there is nothing to look at
        Assert.Equal(["EndsSoon", "NotKnown", "Tolerated"], page.FindAll(".side-column .facts")[0].QuerySelectorAll("a").Select(x => x.GetAttribute("href")!.Split("state=")[1]));
        var text = page.Find(".side-column section").TextContent;
        Assert.Contains("40 other components have no published dates", text, StringComparison.Ordinal);
        Assert.Contains("Something is missing or old", text, StringComparison.Ordinal);
        // A small part of the page must not interrupt a screen reader
        Assert.Empty(page.FindAll("[role=alert]"));
    }

    [Theory]
    [InlineData(null, "There are no support dates.")]
    [InlineData("The support dates are still being read.", "The support dates are still being read.")]
    public void UnknownSupportSaysWhy(string? problem, string expected)
    {
        Answer("overview", CreateOverview());
        Answer("support?use=InUse&toFix=true&take=1", new SupportList { Counts = null, Items = [], Total = 0, NotCovered = 0, FromDistribution = 0 }, problem == null ? [] : [problem]);

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Equal(["Not known. This does not mean that everything is supported.", expected], page.FindAll(".side-column section")[0].QuerySelectorAll("p:not(.note)").Select(x => Normalize(x.TextContent)).Where(x => !x.StartsWith("Products in use", StringComparison.Ordinal))));

        Answer("support?use=InUse&toFix=true&take=1", new SupportList { Counts = new Dictionary<SupportState, int> { [SupportState.Ended] = 2, [SupportState.EndsSoon] = 0, [SupportState.NotKnown] = 0, [SupportState.Supported] = 0 }, Items = [], Total = 2, NotCovered = 0, FromDistribution = 0 });
        page.Find(".side-column button").Click();
        page.WaitForAssertion(() => Assert.Equal("2", page.Find(".side-column .facts a").TextContent));
    }

    [Theory]
    [InlineData(0, 0, "Not known. No build is in use.")]
    [InlineData(1, 0, "Not known. No build in use has an SBOM.")]
    public void WithoutABuildInUseThereAreNoCountsOfSupport(int environments, int builds, string expected)
    {
        Answer("overview", CreateOverview() with { Environments = environments, BuildsInUse = builds });

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Contains(expected, Normalize(page.Find(".side-column section").TextContent), StringComparison.Ordinal));
        Assert.Empty(page.Find(".side-column section").QuerySelectorAll(".fact"));
        Assert.DoesNotContain(_host.Paths, x => x.Contains("support?", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1, "2 vulnerabilities in use", "0 are urgent. Counted only in builds that an environment uses, and in VMs that send their packages.")]
    [InlineData(0, "No build is in use", "The hub does not know which builds run somewhere.")]
    public void AVmIsInUseWithoutAnyEnvironment(int builds, string expected, string text)
    {
        Answer("overview", CreateOverview() with { Environments = 0, Vms = 1, BuildsInUse = builds, FindingsInUse = builds * 2, UrgentInUse = 0, Top = [] });

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Equal(expected, page.Find("h1").TextContent));
        Assert.StartsWith(text, Normalize(page.Find(".head p").TextContent), StringComparison.Ordinal);
    }

    [Fact]
    public void ASearchThatCouldNotStartSaysWhy()
    {
        _host.Answers["search?q=openssl"] = (HttpStatusCode.ServiceUnavailable, """{"reason":"Another search is still running. Try again in a moment."}""");
        Go("search?q=openssl");

        var page = Render<SearchPage>();

        page.WaitForAssertion(() => Assert.Contains("Another search is still running. Try again in a moment.", page.Find("[role=alert]").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnExceptionThatIsNotEnoughSaysWhy()
    {
        const string Address = "support-line?product=quill&line=1%2B";
        await SignInAsync(Role.Editor);
        Answer(Address, CreateLine() with { Usage = [CreateUsage("east"), CreateUsage("west")], NotEnoughIn = ["east"], Exceptions = [CreateException() with { IsNeeded = false, IsWithoutEffect = true }] });
        Go(Address);
        var page = Render<SupportLinePage>(x => x.Add(p => p.TabId, "exceptions"));

        page.WaitForAssertion(() => Assert.Contains("An exception is not enough in east, because a VM there is also in another environment without one. So it is still open there.", page.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("Tolerated in", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Every environment that runs it has an exception", page.Markup, StringComparison.Ordinal);
        Assert.Contains("Does not count now", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("No longer needed", page.Markup, StringComparison.Ordinal);
        // It has one already
        Assert.Equal(["west", "Everywhere, also in the newest builds and in later environments"], page.FindAll("fieldset label").Select(x => x.TextContent.Trim()));

        _host.Answers["exceptions"] = (HttpStatusCode.OK, """{"step":"Done"}""");
        Answer(Address, CreateLine() with { Usage = [CreateUsage("east"), CreateUsage("west")], NotEnoughIn = ["east", "west"], Exceptions = [CreateException()] });
        page.Find("fieldset input").Change(true);
        page.Find("form").Submit();
        page.WaitForAssertion(() => Assert.Contains("The exception is saved, but it is not enough yet.", page.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("The exception counts now.", page.Markup, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheFormOfAnExceptionSaysWhatItCoversOnVms(bool isOnVms)
    {
        await SignInAsync(Role.Administrator);
        Answer("support-line?product=quill&line=1", new SupportDetail { Summary = CreateSupport() with { State = SupportState.Ended }, IsOwn = false, LatestVersion = null, Components = [], Containers = [], Applications = [], Bundles = [], Usage = [CreateUsage("east")], NewestBuilds = [], OnVms = isOnVms, Files = [] });
        Go("support-line?product=quill&line=1&tab=exceptions");

        var page = Render<SupportLinePage>();

        page.WaitForAssertion(() => Assert.Single(page.FindAll("form")));
        Assert.Equal(isOnVms, page.Markup.Contains("An exception for an environment also covers its VMs and what runs on them.", StringComparison.Ordinal));
    }

    [Fact]
    public void WhatRunsWithoutAnSbomCanLoseItsSupportToo()
    {
        Answer("overview", CreateOverview() with { MissingTotal = 1, Missing = [new MissingBuild { Build = _orders with { Id = null }, Bundles = [], Environments = ["test"] }] });
        Answer("support?use=InUse&toFix=true&take=1", new SupportList { Counts = Enum.GetValues<SupportState>().ToDictionary(x => x, _ => 0), Items = [], Total = 0, NotCovered = 0, FromDistribution = 0 });

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Contains("Something in use has no SBOM, so there can be more.", Normalize(page.Find(".side-column section").TextContent), StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheOverviewDoesNotWaitForTheSupportDates()
    {
        Answer("overview", CreateOverview());
        _host.Gate = new TaskCompletionSource();
        _host.GatedPath = "support?";

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Equal("Reading the dates…", page.Find(".side-column [role=status]").TextContent));
        Assert.Equal("0 vulnerabilities in use", page.Find("h1").TextContent);

        // Leaving meanwhile stops the request, and is no error
        await DisposeComponentsAsync();
        Assert.True(_host.LastToken.IsCancellationRequested);
        _host.Gate.SetResult();
        Assert.False(Renderer.UnhandledException.IsCompleted);
    }

    [Fact]
    public void UnknownSupportOnTheOverviewIsNotZero()
    {
        Answer("overview", CreateOverview());

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Contains("Not known.", page.Find(".side-column section").TextContent, StringComparison.Ordinal));
        Assert.Empty(page.Find(".side-column section").QuerySelectorAll(".fact"));
        // The rest of the page does not depend on it
        Assert.Equal("0 vulnerabilities in use", page.Find("h1").TextContent);
        Assert.Empty(page.FindAll("[role=alert]"));
    }

    [Fact]
    public void AnEnvironmentSaysHowOldItsDataAre()
    {
        EnvironmentSummary Create(string name, DataAge age, EndState reports) => new() { Name = name, Applications = [], Containers = 1, Findings = 0, Missing = 0, UncheckedComponents = 0, Age = age, Reports = reports };
        Answer("environments", (IReadOnlyList<EnvironmentSummary>)[Create("over", new(_readAt), EndState.Over), Create("soon", new(_readAt), EndState.Soon), Create("new", new(_readAt), EndState.Live), Create("unknown", new(null), EndState.Live)]);
        var page = Render<EnvironmentsPage>();
        page.WaitForAssertion(() => Assert.Equal(4, page.FindAll("tbody tr").Count));

        var cells = page.FindAll("tbody tr td:last-child").Select(x => (x.QuerySelector("time") != null, x.QuerySelector(".badge.medium, .badge.unknown")?.TextContent, x.TextContent.Contains("Not known", StringComparison.Ordinal)));
        Assert.Equal([(true, "Over", false), (true, "Ends soon", false), (true, null, false), (false, null, true)], cells);
    }

    [Fact]
    public void ALongTableIsShownInParts()
    {
        Answer("environments", (IReadOnlyList<EnvironmentSummary>)[.. Enumerable.Range(0, 120).Select(x => new EnvironmentSummary { Name = $"env-{x}", Applications = [], Containers = 1, Findings = null, Missing = 0, UncheckedComponents = 0 })]);
        var page = Render<EnvironmentsPage>();
        page.WaitForAssertion(() => Assert.Equal(50, page.FindAll("tbody tr").Count));
        Assert.Contains("Showing 50 of 120", page.Find(".more").TextContent, StringComparison.Ordinal);
        Assert.Equal("Not known", page.Find("tbody .number").TextContent);

        page.Find(".more button").Click();
        page.Find(".more button").Click();

        Assert.Equal(120, page.FindAll("tbody tr").Count);
        Assert.Empty(page.FindAll(".more"));
    }

    [Fact]
    public void ABuildWarnsOnEveryTabThatItsSbomIsShort()
    {
        Answer($"builds/{_orders.Id}", new BuildDetail { Build = _orders, IsLatest = true, Lines = [], IsClosed = false, Environments = [], Contents = [], Bundles = [], Related = [], Components = [], Shorter = new(_orders with { Version = "4.1.0" }, 120, 1) });
        var page = Render<BuildPage>(x => x.Add(p => p.Id, _orders.Id!.Value));

        page.WaitForAssertion(() => Assert.Contains("It has 1 component, and an earlier build, 4.1.0, has 120.", Normalize(page.Find(".notice").TextContent), StringComparison.Ordinal));

        page.Render(x => x.Add(p => p.TabId, "components"));
        Assert.Single(page.FindAll(".notice"));
    }

    [Fact]
    public void ABuildShowsWhatWasNotChecked()
    {
        var address = $"builds/{_orders.Id}";
        Answer(address, new BuildDetail
        {
            Build = _orders,
            IsLatest = false,
            Lines = ["4.2"],
            IsClosed = true,
            Environments = [],
            Contents = [],
            Bundles = [],
            Related = [],
            Components = [new ComponentRow { Name = "Acme.Labels", Version = "", Result = CheckResult.NotIdentified, Findings = [] }],
        });

        var page = Render<BuildPage>(x => x.Add(p => p.Id, _orders.Id!.Value));

        page.WaitForAssertion(() => Assert.Equal("Orders 4.2.96", page.Find("h1").TextContent));
        Assert.Contains("The hub never checked this build.", page.Markup, StringComparison.Ordinal);
        Assert.Equal(["Line 4.2", "Retired"], page.FindAll(".head .badge").Select(x => x.TextContent));
        Assert.Equal(["Not known", "Not known", "0", "1"], page.FindAll(".tiles dd").Select(x => x.TextContent.Trim()));
        Assert.Equal($"build/{_orders.Id}/components?show=NotChecked", page.Find(".tiles a").GetAttribute("href"));
        Assert.Equal("applications", Services.GetRequiredService<PagePlace>().Menu);

        page.Render(x => x.Add(p => p.TabId, "components"));

        Assert.Equal("Not identified", page.Find("tbody .badge").TextContent);
        Assert.Equal(["To fix 0", "Not checked 1", "All 1"], page.FindAll(".segments button").Select(x => x.TextContent));
        Assert.Equal("true", page.FindAll(".segments button")[2].GetAttribute("aria-pressed"));
    }

    [Theory]
    [InlineData(-1, false, "", "The last SBOM was not checked yet.")]
    [InlineData(-1, true, "", null)]
    [InlineData(1, true, "", null)]
    [InlineData(1, true, "Invented scanner", "Not checked by Invented scanner, so there can be more vulnerabilities.")]
    public void ABuildSaysWhatWasNotChecked(int minutes, bool isAnalyzed, string notCheckedBy, string? note)
    {
        var build = new BuildDetail { Build = _orders, IsLatest = false, Lines = [], IsClosed = false, Environments = [], Contents = [], Bundles = [], Related = [], Components = [], OpenFindings = null, ImportedAt = _readAt, AnalyzedAt = _readAt.AddMinutes(minutes), IsAnalyzed = isAnalyzed, NotCheckedBy = notCheckedBy.Length > 0 ? [notCheckedBy] : [] };
        Answer($"builds/{_orders.Id}", build);

        var page = Render<BuildPage>(x => x.Add(p => p.Id, _orders.Id!.Value));

        page.WaitForAssertion(() => Assert.Contains("Last checked", page.Markup, StringComparison.Ordinal));
        foreach (var text in new[] { "The last SBOM was not checked yet.", "Not checked by" })
        {
            Assert.Equal(note?.StartsWith(text, StringComparison.Ordinal) == true, page.Markup.Contains(text, StringComparison.Ordinal));
        }

        Assert.Contains(note ?? "", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void ABuildHasATabOnlyForWhatItHas()
    {
        var support = new BuildSupport { Rows = [new BuildSupportRow { Product = "quill", Line = "1", Name = "Quill 1", Version = "1.0", State = SupportState.Ended, PolicyLink = "https://quill.example.com/support" }], NotCovered = 0 };
        var build = new BuildDetail
        {
            Build = _orders,
            IsLatest = false,
            Lines = [],
            IsClosed = false,
            Environments = ["test"],
            Contents = [],
            Bundles = [],
            Related = [],
            Components = [new ComponentRow { Name = "Quill", Version = "1.0", Result = CheckResult.Found, Rating = new Rating(Severity.High, 7.5), Findings = [new ComponentFinding("CVE-2026-1", "x")] }],
            OpenFindings = 1,
            Support = support,
        };
        Answer($"builds/{_orders.Id}", build);

        var page = Render<BuildPage>(x => x.Add(p => p.Id, _orders.Id!.Value));

        page.WaitForAssertion(() => Assert.Equal(["Summary", "Components 1", "End of life 1", "Where it is used 1"], GetTabs(page)));
        Assert.Equal(["1", "1", "1", "0"], page.FindAll(".tiles dd").Select(x => x.TextContent.Trim()));

        page.Render(x => x.Add(p => p.TabId, "end-of-life"));
        Assert.Equal("https://quill.example.com/support", page.Find("tbody .outside").GetAttribute("href"));
        Assert.Equal("End of life 1", GetTab(page));

        // An address from before, or a wrong one, leads to the first tab
        page.Render(x => x.Add(p => p.TabId, "changes"));
        Assert.Equal("Summary", GetTab(page));
        Assert.Single(_host.Paths);
    }

    [Theory]
    [InlineData("1.34", "Deprecated since 1.34")]
    [InlineData(null, "Deprecated")]
    public void ABuildSaysThatAnApiWithoutARetirementDateIsDeprecated(string? since, string expected)
    {
        var entry = new RetirementEntry { Name = "example.com/v1beta1 Widget", Search = "Widget", State = RetirementState.Deprecated, Deprecated = since == null ? null : new(since, false) };
        Answer($"builds/{_orders.Id}", new BuildDetail { Build = _orders, IsLatest = false, Lines = [], IsClosed = false, Environments = [], Contents = [], Bundles = [], Related = [], Components = [], Platforms = [new BuildPlatform("Kubernetes", [entry])] });

        var page = Render<BuildPage>(x => x.Add(p => p.Id, _orders.Id!.Value).Add(p => p.TabId, "platforms"));

        page.WaitForAssertion(() => Assert.Equal("No retirement date", page.Find("tbody .badge").TextContent));
        Assert.Equal(expected, page.Find("tbody td small").TextContent);
        Assert.Equal("Retirement", page.FindAll("thead th")[1].TextContent);
    }

    [Fact]
    public void ABuildWithoutContentIsNotCalledSafe()
    {
        Answer($"builds/{_orders.Id}", new BuildDetail { Build = _orders, IsLatest = false, Lines = [], IsClosed = false, Environments = [], Contents = [], Bundles = [], Related = [], Components = [] });

        var page = Render<BuildPage>(x => x.Add(p => p.Id, _orders.Id!.Value));

        page.WaitForAssertion(() => Assert.Equal(["Not known", "Not known", "0", "Not known"], page.FindAll(".tiles dd").Select(x => x.TextContent.Trim())));
        Assert.Contains("It can contain anything.", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void ABundleHasOnlyItsContent()
    {
        var bundle = _orders with { Kind = BuildKind.Bundle, Name = "Suite" };
        Answer($"builds/{bundle.Id}", new BuildDetail { Build = bundle, IsLatest = true, Lines = [], IsClosed = false, Environments = [], Contents = [new BundleContent { Container = _orders with { Kind = BuildKind.Container }, Applications = [_orders] }], Bundles = [], Related = [], Components = [] });

        var page = Render<BuildPage>(x => x.Add(p => p.Id, bundle.Id!.Value));

        page.WaitForAssertion(() => Assert.Single(page.FindAll("tbody tr")));
        Assert.Empty(page.FindAll(".tabs"));
        Assert.Equal("bundles", Services.GetRequiredService<PagePlace>().Menu);
    }

    [Fact]
    public void AVulnerabilityLinksToItsDatabases()
    {
        ShowFinding(CreateDetail() with
        {
            Summary = CreateFinding() with { Vulnerability = "CVE-2026-1234" },
            OtherNames = ["GHSA-aaaa-bbbb-cccc"],
            Sources =
            [
                new FindingSource { Plugin = "Invented", Source = "NVD", Name = "CVE-2026-1234", Rating = new Rating(Severity.High, 7.5) },
                new FindingSource { Plugin = "Invented", Source = "GITHUB", Name = "GHSA-aaaa-bbbb-cccc", Rating = new Rating(Severity.High, null) },
                new FindingSource { Plugin = "Invented", Source = "INTERNAL", Name = "INT-7", Rating = new Rating(Severity.Low, null) },
            ],
        });

        var page = Render<FindingPage>();

        page.WaitForAssertion(() => Assert.Equal("CVE-2026-1234", page.Find("h1").TextContent));
        Assert.Equal("https://www.cve.org/CVERecord?id=CVE-2026-1234", page.Find(".head .outside").GetAttribute("href"));
        Assert.Equal(["https://nvd.nist.gov/vuln/detail/CVE-2026-1234", "https://github.com/advisories/GHSA-aaaa-bbbb-cccc"], page.FindAll("tbody .outside").Select(x => x.GetAttribute("href")));
        Assert.All(page.FindAll(".outside"), x => Assert.Equal(("_blank", "noopener noreferrer"), (x.GetAttribute("target"), x.GetAttribute("rel"))));
        Assert.Contains("INT-7", page.FindAll("tbody tr")[2].TextContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("NVD", "CVE-2026-1", null)]
    [InlineData("NVD", "CVE-2026-1234", "https://nvd.nist.gov/vuln/detail/CVE-2026-1234")]
    [InlineData("OSV", "DEBIAN-CVE-2026-1234", "https://osv.dev/vulnerability/DEBIAN-CVE-2026-1234")]
    [InlineData("OSV", "../../login?x=1", null)]
    [InlineData("OSV", "MAL-2026-1\n", null)]
    [InlineData("SNYK", "SNYK-JS-1", null)]
    [InlineData("SNYK", "CVE-2026-1234", "https://www.cve.org/CVERecord?id=CVE-2026-1234")]
    [InlineData("GITHUB", "GHSA-aaaa-bbbb-cccc/../..", null)]
    public void OnlyANumberWithAKnownFormBecomesALink(string source, string number, string? expected) =>
        Assert.Equal(expected, VulnerabilityLinks.Find(source, number));

    [Fact]
    public void TheListOfVulnerabilitiesFiltersBySeverity()
    {
        var list = new FindingList { Counts = CreateCounts(), Severities = new Dictionary<Severity, int> { [Severity.High] = 1, [Severity.Unassigned] = 2 }, Items = [CreateFinding()], Total = 3 };
        Answer("vulnerabilities?use=InUse&take=50", list);
        Answer("vulnerabilities?use=InUse&severity=High&take=50", list with { Total = 1 });
        Go("vulnerabilities");
        var page = Render<FindingsPage>();
        page.WaitForAssertion(() => Assert.Equal(["All severities", "Critical 0", "High 1", "Medium 0", "Low 0", "Severity not known 2"], page.FindAll(".severities button").Select(x => Normalize(x.TextContent))));

        var gate = _host.Gate = new TaskCompletionSource();
        page.FindAll(".severities button")[2].Click();

        // The filters stay while the list is read, so the keyboard keeps its place. The old list is marked as such
        Assert.NotNull(page.Find(".kept-content[aria-busy=true] table"));
        Assert.Equal("High", Normalize(page.Find(".severities [aria-pressed=true]").TextContent));
        gate.SetResult();

        Assert.EndsWith("vulnerabilities?use=InUse&severity=High", Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
        page.WaitForAssertion(() => Assert.Equal("High 1", Normalize(page.Find(".severities [aria-pressed=true]").TextContent)));
        Assert.StartsWith("1 vulnerability matches these filters", page.Find("[role=status]").TextContent.Trim(), StringComparison.Ordinal);
    }

    [Fact]
    public void WhatWasDecidedCanBeFoundAlsoWhenTheRestIsNotKnown()
    {
        Answer("vulnerabilities?use=InUse&take=50", new FindingList { Counts = null, Items = [], Total = 0, Decided = 5, FalseAlarms = 1, Covered = 2 });
        Go("vulnerabilities");

        var page = Render<FindingsPage>();

        page.WaitForAssertion(() => Assert.Equal(["5 with a decision", "1 false alarm", "2 covered by an exception"], page.FindAll(".card a").Select(x => x.TextContent)));
        Assert.Contains("The vulnerabilities are not known.", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void TheUrgentOnesCanBeShownAlone()
    {
        var list = new FindingList { Counts = CreateCounts(), Items = [CreateFinding() with { IsExploited = true, Likelihood = 0.123, IsUrgent = true }, CreateFinding() with { Vulnerability = "CVE-2026-2", Likelihood = 0.0004 }], Total = 2, Urgent = 1 };
        Answer("vulnerabilities?use=InUse&take=50", list);
        Answer("vulnerabilities?use=InUse&urgent=true&take=50", list with { Items = [list.Items[0]], Total = 1, WithoutLikelihood = 2 });
        Go("vulnerabilities");
        var page = Render<FindingsPage>();
        page.WaitForAssertion(() => Assert.Equal(["Used by attackers"], page.FindAll("td .critical").Select(x => x.TextContent)));
        Assert.Equal(["Likelihood 12 %", "Likelihood under 0.1 %"], page.FindAll("td:nth-child(2) small").Select(x => Normalize(x.TextContent)));
        Assert.Equal("Urgent (1)", Normalize(page.Find("label.check").TextContent));

        page.Find("label.check input").Change(true);

        Assert.EndsWith("vulnerabilities?use=InUse&urgent=true", Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
        page.WaitForAssertion(() => Assert.Single(page.FindAll("tbody tr")));
        Assert.Contains("2 other vulnerabilities have no likelihood, so it is not known whether they are urgent.", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void SeveralSeveritiesCanBeChosen()
    {
        var list = new FindingList { Counts = CreateCounts(), Severities = new Dictionary<Severity, int> { [Severity.High] = 1 }, Items = [CreateFinding()], Total = 1 };
        Answer("vulnerabilities?use=InUse&severity=High&take=50", list);
        Answer("vulnerabilities?use=InUse&severity=Critical&severity=High&take=50", list);
        Go("vulnerabilities?severity=high");
        var page = Render<FindingsPage>();
        page.WaitForAssertion(() => Assert.Equal(["High 1"], GetChosen(page)));

        page.FindAll(".severities button")[1].Click();
        Assert.EndsWith("vulnerabilities?use=InUse&severity=Critical&severity=High", Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
        page.WaitForAssertion(() => Assert.Equal(["Critical 0", "High 1"], GetChosen(page)));

        page.FindAll(".severities button")[1].Click();
        page.WaitForAssertion(() => Assert.Equal(["High 1"], GetChosen(page)));
    }

    [Fact]
    public void AnOldAddressForTheSevereOnesStillWorks()
    {
        Answer("vulnerabilities?use=InUse&severity=Critical&severity=High&take=50", new FindingList { Counts = CreateCounts(), Items = [CreateFinding()], Total = 1 });
        Go("vulnerabilities?use=InUse&severe=true");

        var page = Render<FindingsPage>();

        page.WaitForAssertion(() => Assert.Equal(["Critical 0", "High 0"], GetChosen(page)));
        Assert.Single(page.FindAll("tbody tr"));
    }

    [Fact]
    public void TheProductsHavePagesOfTheirOwn()
    {
        var product = new Product { Name = "Orders", Newest = _orders, Environments = 1, VersionsInUse = 1, MostUsed = _orders, FindingsInUse = 2, FindingsInNewest = null };
        Answer("products", new ProductList { Applications = [product, product with { Name = "Shop" }], Containers = [product with { Name = "registry/orders" }], Bundles = [] });

        var applications = Render<ApplicationsPage>();
        applications.WaitForAssertion(() => Assert.Equal(["Orders", "Shop"], applications.FindAll("tbody th a").Select(x => x.TextContent)));
        applications.Find("input").Input("sho");
        Assert.Equal("Shop", Assert.Single(applications.FindAll("tbody th a")).TextContent);

        var containers = Render<ContainersPage>();
        containers.WaitForAssertion(() => Assert.Equal("registry/orders", Assert.Single(containers.FindAll("tbody th a")).TextContent));

        var bundles = Render<BundlesPage>();
        bundles.WaitForAssertion(() => Assert.Contains("The hub has no bundle.", bundles.Find(".empty").TextContent, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(EndState.Over, "something else can run there now")]
    [InlineData(EndState.Soon, "1 report ends soon")]
    [InlineData(EndState.Live, null)]
    public void AnEnvironmentWarnsBeforeAReportEnds(EndState state, string? expected)
    {
        Answer("environment?name=test", new EnvironmentDetail { Name = "test", Applications = [], Containers = [], Findings = 0, Missing = [], Bundles = [], NotCheckedComponents = 0, NotIdentifiedComponents = 0, Age = new(_readAt), Reports = [CreateReport(state)] });
        Go("environment?name=test");

        var page = Render<EnvironmentPage>();

        page.WaitForAssertion(() => Assert.Contains("Last report:", page.Find(".head p").TextContent, StringComparison.Ordinal));
        var notices = page.FindAll(".notice").Select(x => Normalize(x.TextContent)).ToList();
        Assert.True(expected == null ? notices.Count == 0 : notices.Single().Contains(expected, StringComparison.Ordinal), string.Join(" | ", notices));
        Assert.DoesNotContain("Not known", page.Find(".head p").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEnvironmentSaysOnItsFirstTabWhatIsMissing()
    {
        Answer("environment?name=test", new EnvironmentDetail { Name = "test", Applications = [], Containers = [], Findings = null, Missing = [new MissingBuild { Build = _orders with { Id = null }, Bundles = [], Environments = ["test"] }], Bundles = [new BundleMatch(_orders, 1, 3, false)], NotCheckedComponents = 4, NotIdentifiedComponents = null });
        Go("environment?name=test");

        var page = Render<EnvironmentPage>();

        page.WaitForAssertion(() => Assert.Equal(["Applications 0", "Containers 0", "Cluster 0", "Bundles 1", "Not checked", "Reported"], GetTabs(page)));
        Assert.Equal("The number of vulnerabilities is not known. 1 build without an SBOM. The number of components that were not checked is not known. Last report: Not known.", string.Join(' ', page.Find(".head p").TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));

        page.Render(x => x.Add(p => p.TabId, "bundles"));
        Assert.Equal("1 of 3", page.Find("tbody td").FirstChild!.TextContent.Trim());
        Assert.Equal("Not linked", page.Find("tbody td small").TextContent);

        page.Render(x => x.Add(p => p.TabId, "not-checked"));
        Assert.Equal(["1", "4", "Not known"], page.FindAll(".tiles dd").Select(x => x.TextContent.Trim()));
    }

    [Fact]
    public void AClusterHasAPageOfItsOwn()
    {
        var cluster = _orders with { Kind = BuildKind.Cluster, Name = "cluster-a", Version = "1.33.4" };
        var product = new Product { Name = "cluster-a", Newest = cluster, Environments = 2, VersionsInUse = 1, MostUsed = cluster, FindingsInUse = 6, FindingsInNewest = 6 };
        Answer("products", new ProductList { Applications = [], Containers = [], Clusters = [product], Bundles = [] });
        Answer($"builds/{cluster.Id}", new BuildDetail { Build = cluster, IsLatest = true, Lines = [], IsClosed = false, Environments = ["test"], Contents = [], Bundles = [], Related = [], Components = [] });

        var clusters = Render<ClustersPage>();
        clusters.WaitForAssertion(() => Assert.Equal("cluster-a", Assert.Single(clusters.FindAll("tbody th")).TextContent.Trim()));

        // Containers and bundles say nothing about a cluster
        var page = Render<BuildPage>(x => x.Add(p => p.Id, cluster.Id!.Value).Add(p => p.TabId, "usage"));
        page.WaitForAssertion(() => Assert.Single(page.FindAll("tbody tr")));
        Assert.Empty(page.FindAll(".side-column"));
    }

    [Fact]
    public void AVmHasAListAPageAndAnEnvironment()
    {
        Answer<IReadOnlyList<VmSummary>>("vms", [CreateVm()]);
        Answer("environment?name=test", CreateEnvironment(CreateVm()));
        Answer($"builds/{_vm.Id}", CreateVmPage());

        var list = Render<VmsPage>();
        list.WaitForAssertion(() => Assert.Equal(["web-01", "ubuntu 24.04", "test", "3", "Supported until 2029-05-31", "2026-01-01"], GetRow(list)));
        var address = list.Find("tbody th a").GetAttribute("href");
        Assert.Contains("Physical servers count too.", list.Markup, StringComparison.Ordinal);

        // The same VM next to the cluster, where nobody has to read the name of the environment again
        Go("environment?name=test");
        var environment = Render<EnvironmentPage>(x => x.Add(p => p.TabId, "vms"));
        environment.WaitForAssertion(() => Assert.Equal(["web-01", "ubuntu 24.04", "3", "Supported until 2029-05-31", "2026-01-01"], GetRow(environment)));
        Assert.Equal(["Applications 0", "Containers 0", "Cluster 0", "VMs 1", "Bundles 0", "Not checked 0", "Reported"], GetTabs(environment));
        Assert.Equal(address, environment.Find("tbody th a").GetAttribute("href"));

        Assert.Equal($"build/{_vm.Id}", address);
        var page = Render<BuildPage>(x => x.Add(p => p.Id, _vm.Id!.Value));
        page.WaitForAssertion(() => Assert.Equal("web-01", page.Find("h1").TextContent));
        Assert.Contains("Operating system: ubuntu 24.04. It is in 1 environment.", Normalize(page.Find(".head p").TextContent), StringComparison.Ordinal);
        Assert.Equal(["Summary", "Packages 0", "End of life", "What runs on it 1", "Where it is 1"], GetTabs(page));
        // It has no other one, so nothing is newer or older than this
        Assert.Empty(page.FindAll(".badges .badge"));
        Assert.Empty(page.FindAll(".notice"));
        Assert.Equal("vms", Services.GetRequiredService<PagePlace>().Menu);

        page.Render(x => x.Add(p => p.TabId, "runs"));
        Assert.Equal("shop", page.Find("tbody th").TextContent);
        page.Render(x => x.Add(p => p.TabId, "usage"));
        Assert.Empty(page.FindAll(".side-column"));
    }

    [Fact]
    public void AVulnerablePackageLeadsToItsVm()
    {
        var application = _orders with { Name = "web-01", Version = "1.0" };
        ShowFinding(CreateDetail() with
        {
            Applications = [application],
            Vms = [_vm],
            Usage = [new UsageRow { Environment = "test", Applications = [_vm], Containers = [] }],
        });

        var page = Render<FindingPage>(x => x.Add(p => p.TabId, "usage"));

        page.WaitForAssertion(() => Assert.Equal(["0 containers", "1 application", "1 VM", "0 bundles", "1 environment"], page.FindAll(".step").Select(x => Normalize($"{x.Children[0].TextContent} {x.Children[1].TextContent}"))));
        var link = page.FindAll(".step a")[1];
        Assert.Equal(("web-01 (VM)", $"build/{_vm.Id}"), (link.TextContent, link.GetAttribute("href")));
        Assert.Equal("Not in a container", page.FindAll("tbody td")[1].TextContent.Trim());
        IReadOnlyList<ProductLink> products = [new ProductLink("web-01", application.Id!.Value, "1.0"), new ProductLink("web-01", _vm.Id!.Value, "") { IsVm = true }];
        Assert.Equal("In web-01, web-01 (VM)", Normalize(Render<InProducts>(x => x.Add(p => p.Items, products)).Nodes.Aggregate("", (x, node) => x + node.TextContent)));
    }

    [Fact]
    public void AVmThatNobodyCheckedNeverLooksSafe()
    {
        var vm = new VmSummary { Build = _vm with { Id = null }, Environments = ["test"], RunsSomething = true };
        Answer<IReadOnlyList<VmSummary>>("vms", [vm]);
        Answer("environment?name=test", CreateEnvironment(vm) with { Findings = null, Missing = [new MissingBuild { Build = vm.Build, Bundles = [], Environments = ["test"] }] });
        Go("environment?name=test");

        var list = Render<VmsPage>();
        list.WaitForAssertion(() => Assert.Equal(["web-01 No SBOMWhat runs on it", "Not known", "test", "Not checked", "Not known", "None was uploaded"], GetRow(list)));
        Assert.Empty(list.FindAll(".badge.good"));
        Assert.Equal("environment?name=web-01", list.Find("tbody th a").GetAttribute("href"));

        var environment = Render<EnvironmentPage>(x => x.Add(p => p.TabId, "not-checked"));
        environment.WaitForAssertion(() => Assert.Contains("1 build without an SBOM.", environment.Find(".head p").TextContent, StringComparison.Ordinal));
        Assert.Equal("web-01 (VM) No SBOM VM", Normalize(string.Join(' ', environment.Find("tbody th").Children.Select(x => x.TextContent))));
    }

    [Fact]
    public void OldAndShortDataAreOnEachPageOfAVm()
    {
        var vm = CreateVm() with { IsOld = true, System = new VmSystem("arch", "", SupportState.NotKnown, null), Urgent = 0 };
        Answer<IReadOnlyList<VmSummary>>("vms", [vm]);
        Answer("environment?name=test", CreateEnvironment(vm) with { VmsWithOldReports = ["web-01"] });
        Answer("overview", CreateOverview() with { Vms = 3, OldVms = ["web-01"], OverVms = ["web-02"], EndingVms = ["web-03"] });
        Answer($"builds/{_vm.Id}", CreateVmPage() with { Vm = CreateVmPage().Vm! with { IsOld = true, System = vm.System, Components = 400, ComponentsBefore = 1000, Containers = [] } });
        Go("environment?name=test");

        var list = Render<VmsPage>();
        list.WaitForAssertion(() => Assert.Equal(["web-01", "arch, version not known", "test", "0", "Not known", "2026-01-01 Old"], GetRow(list)));

        var environment = Render<EnvironmentPage>();
        environment.WaitForAssertion(() => Assert.Equal(
            ["For 1 VM here, nobody repeated in time what runs on it, so something else can run there now: web-01", "The SBOM of 1 VM here is old, so what was installed or updated there since then is not checked: web-01"],
            environment.FindAll(".notice").Select(x => Normalize(x.TextContent))));

        var overview = Render<OverviewPage>();
        overview.WaitForAssertion(() => Assert.Equal(3, overview.FindAll(".notice").Count));
        Assert.Contains("The SBOM of 1 VM is old", Normalize(overview.Markup.Replace("<a href=\"vms\">", "", StringComparison.Ordinal).Replace("</a>", "", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Contains("The reports of 1 VM: web-03", overview.Markup, StringComparison.Ordinal);

        var page = Render<BuildPage>(x => x.Add(p => p.Id, _vm.Id!.Value));
        page.WaitForAssertion(() => Assert.Equal(["Old SBOM"], page.FindAll(".badges .badge").Select(x => x.TextContent)));
        Assert.Contains("It has 400 components, and an earlier one had 1,000.", page.FindAll(".notice")[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("What was installed or updated since then is not checked.", page.FindAll(".notice")[1].TextContent, StringComparison.Ordinal);
        page.Render(x => x.Add(p => p.TabId, "runs"));
        Assert.Contains("Nobody reported what runs on it, so its containers and applications are not checked.", page.Find(".note").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void AReportAboutAVmLeadsToWhatRunsOnIt()
    {
        Answer("expiry", new ExpiryInfo { Mode = CheckMode.On, HasStarted = true, Reports = [CreateReport(EndState.Over) with { Place = "web-01", Vm = _vm }, CreateReport(EndState.Over)], Builds = [new EndingBuild(_vm, _readAt, EndState.Soon)], Kept = [] });

        var page = Render<ExpiryPage>();

        page.WaitForAssertion(() => Assert.Equal([("web-01 (VM)", $"build/{_vm.Id}/runs"), ("test", "environment?name=test"), ("web-01 (VM)", $"build/{_vm.Id}")], page.FindAll("tbody a").Select(x => (x.TextContent, x.GetAttribute("href")!))));
    }

    [Fact]
    public void AVmInNoEnvironmentSaysSoInTheirList()
    {
        var row = new EnvironmentSummary { Name = "test", Applications = [], Containers = 2, Findings = 0, Missing = 0, UncheckedComponents = 0 };
        Answer<IReadOnlyList<EnvironmentSummary>>("environments", [row]);
        var before = Render<EnvironmentsPage>();
        before.WaitForAssertion(() => Assert.Equal(6, before.FindAll("thead th").Count));

        Answer<IReadOnlyList<EnvironmentSummary>>("environments", [row with { Name = "db-01", IsVm = true, Vms = 1 }]);
        var page = Render<EnvironmentsPage>();
        page.WaitForAssertion(() => Assert.Equal("db-01 A VM that is in no environment", string.Join(' ', page.Find("tbody th").Children.Select(x => x.TextContent))));
        Assert.Equal(["0", "2", "1"], page.FindAll("tbody td.number").Select(x => x.TextContent.Trim()));
    }

    [Fact]
    public void ComponentsThatWereNotCheckedAreCountedOnTheTab()
    {
        Answer("environment?name=test", new EnvironmentDetail { Name = "test", Applications = [], Containers = [], Findings = 0, Missing = [], Bundles = [], NotCheckedComponents = 500, NotIdentifiedComponents = 2 });
        Go("environment?name=test");

        var page = Render<EnvironmentPage>();

        page.WaitForAssertion(() => Assert.Equal("Not checked 502", GetTabs(page).SkipLast(1).Last()));
        Assert.Equal("0 open vulnerabilities. 502 components not checked. Last report: Not known.", Normalize(page.Find(".head p").TextContent));
    }

    [Fact]
    public void ATabHasItsPlaceAboveThePage()
    {
        Answer("environment?name=test", new EnvironmentDetail { Name = "test", Applications = [], Containers = [], Findings = 0, Missing = [], Bundles = [], NotCheckedComponents = 0, NotIdentifiedComponents = 0 });
        Go("environment/bundles?name=test");

        var layout = Render<MainLayout>(x => x.Add(l => l.Body, b =>
        {
            b.OpenComponent<EnvironmentPage>(0);
            b.AddComponentParameter(1, nameof(EnvironmentPage.TabId), "bundles");
            b.CloseComponent();
        }));

        layout.WaitForAssertion(() => Assert.Equal(["Overview", "Environments", "test", "Bundles"], layout.FindAll(".crumbs li").Select(x => x.TextContent.Trim())));
        Assert.Equal("environment?name=test", layout.FindAll(".crumbs a")[2].GetAttribute("href"));
    }

    [Fact]
    public void TheMenuShowsTheVersion()
    {
        var version = Render<MainLayout>().Find(".version");

        Assert.Matches(@"^Vardhall [0-9]+\.[0-9]+\.[0-9]+", version.TextContent);
        Assert.DoesNotContain("+", version.TextContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "Overview")]
    [InlineData("vulnerability?vulnerability=a", "Vulnerabilities")]
    [InlineData("environment/bundles?name=a", "Environments")]
    [InlineData("search?q=quill", "Search")]
    [InlineData("components?q=quill", "Search")]
    [InlineData("products", "Applications")]
    [InlineData("kubernetes-apis", "Kubernetes")]
    [InlineData("platform/kubernetes?use=InUse", "Kubernetes")]
    [InlineData("platform/invented-cloud", "Invented Cloud")]
    [InlineData("environment?name=a", "Environments")]
    [InlineData("support-line?product=a&line=1", "End of life")]
    public async Task TheMenuShowsWhereTheReaderIs(string address, string expected)
    {
        await SignInAsync(Role.Viewer);
        Answer<IReadOnlyList<PlatformLink>>("platforms", [new("kubernetes", "Kubernetes"), new("invented-cloud", "Invented Cloud")]);
        Go(address);

        var layout = Render<MainLayout>();

        layout.WaitForAssertion(() => Assert.Equal(expected, Assert.Single(layout.FindAll("[aria-current=page]")).TextContent));
        Assert.Equal(["Overview", "Search", "Vulnerabilities", "End of life", "Exceptions", "Expiry", "Kubernetes", "Invented Cloud", "Applications", "Containers", "Bundles", "Clusters", "VMs", "Environments"], layout.FindAll("#menu > a").Select(x => x.TextContent));
    }

    [Theory]
    [InlineData("administration", "Summary", new[] { "Administration" })]
    [InlineData("rules", "Rules", new[] { "Administration", "Rules" })]
    [InlineData("Rules", "Rules", new[] { "Administration", "Rules" })]
    [InlineData("limits", "Limits", new[] { "Administration", "Limits" })]
    [InlineData("audit?before=5", "Audit log", new[] { "Administration", "Audit log" })]
    public async Task TheAdministrationHasAMenuOfItsOwn(string address, string expected, string[] place)
    {
        await SignInAsync(Role.Administrator);
        Go(address);

        var layout = Render<MainLayout>();

        Assert.Equal(expected, Assert.Single(layout.FindAll("#menu > [aria-current=page]")).TextContent);
        Assert.Equal(["Summary", "Rules", "Limits", "Plugins", "Accounts", "Keys", "Audit log"], layout.FindAll("#menu > a").Select(x => x.TextContent));
        Assert.Equal(["What counts", "Data sources", "Access"], layout.FindAll("#menu > p").Select(x => x.TextContent));
        Assert.Equal(place, layout.FindAll(".crumbs li").Select(x => x.TextContent.Trim()));
        Assert.Equal("Administration", layout.Find(".bar.administration .areas [aria-current=true]").TextContent);
        Go("expiry");
        layout.WaitForAssertion(() => Assert.Equal("Daily work", layout.Find(".bar:not(.administration) .areas [aria-current=true]").TextContent));
    }

    [Fact]
    public async Task WithoutAnyOfItsClaimsNobodySeesTheAdministration()
    {
        await SignInAsync(Permissions.RisksRead, Permissions.InventoryRead);
        Go("rules");

        var layout = Render<MainLayout>();

        Assert.Empty(layout.FindAll(".areas, .bar.administration"));
        Assert.Contains("Vulnerabilities", layout.Find("#menu").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutAnyClaimOfTheDailyWorkNothingLeadsThere()
    {
        await SignInAsync(Permissions.AuditRead);
        Go("audit");

        Assert.Equal(["Administration"], Render<MainLayout>().FindAll(".bar .areas a").Select(x => x.TextContent));
    }

    [Fact]
    public async Task AnUnknownPageBelongsToTheDailyWork()
    {
        await SignInAsync(Role.Administrator);
        Go("no-such-page");

        var layout = Render<MainLayout>();

        Assert.Empty(layout.FindAll(".bar.administration, [aria-current=page]"));
        Assert.Contains("Vulnerabilities", layout.Find("#menu").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheRulesShowTheirOwnTimeAndTryAgainReadsEverything()
    {
        await SignInAsync(Role.Viewer);
        var page = Render<RulesPage>();
        page.WaitForAssertion(() => Assert.Contains("What the checks found is not known", page.Markup, StringComparison.Ordinal));
        Answer<IReadOnlyList<RuleStatus>>("rules", []);
        Answer<IReadOnlyList<OwnRuleInfo>>("rules/own", []);
        Answer<IReadOnlyList<FalseAlarmCheckStatus>>("false-alarm-checks", [new(FalseAlarmCheck.UbuntuFixed, CheckMode.On, 96, 0)]);

        await page.FindAll("button").First(x => x.TextContent == "Try again").ClickAsync(new());

        page.WaitForAssertion(() => Assert.Contains("Ubuntu packages", page.Markup, StringComparison.Ordinal));
        var api = Services.GetRequiredService<HubApi>();
        Assert.Equal(_readAt, api.ReadAt);

        _host.Answers.Remove("false-alarm-checks");
        var other = Render<RulesPage>();
        other.WaitForAssertion(() => Assert.Contains("What the checks found is not known", other.Markup, StringComparison.Ordinal));
        Assert.Equal(_readAt, api.ReadAt);
    }

    /// <summary>The warning time decides what is over, and what is over ends when the expiry is turned on.</summary>
    [Fact]
    public async Task TheQuestionAboutTheExpiryUsesTheNewLimitsAndNamesWhatIsMissing()
    {
        await SignInAsync(Role.Administrator);
        Answer("expiry", CreateExpiry());
        _host.Answers["PUT limits"] = (HttpStatusCode.NoContent, "");
        var page = Render<LimitsPage>();
        page.WaitForElement(".segments button");
        Answer("expiry", CreateExpiry() with { Reports = [CreateReport(EndState.Over)] }, "The builds are old.");

        await page.FindAll("tbody input")[1].InputAsync(new() { Value = "1" });
        await page.Find("form").SubmitAsync();
        page.WaitForAssertion(() => Assert.Contains("The builds are old.", page.Markup, StringComparison.Ordinal));

        Answer("expiry", CreateExpiry() with { Reports = [CreateReport(EndState.Over), CreateReport(EndState.Over)] });
        await page.FindAll(".segments button")[2].ClickAsync(new());

        page.WaitForAssertion(() => Assert.Contains("2 reports that are over", Normalize(page.Find("[role=alert]").TextContent), StringComparison.Ordinal));
    }

    /// <summary>The new limits can end more than the open question says.</summary>
    [Fact]
    public async Task SavingTheLimitsClosesTheQuestionAboutTheExpiry()
    {
        await SignInAsync(Role.Administrator);
        Answer("expiry", CreateExpiry());
        _host.Answers["PUT limits"] = (HttpStatusCode.NoContent, "");
        var page = Render<LimitsPage>();
        page.WaitForElement(".segments button");
        await page.FindAll(".segments button")[2].ClickAsync(new());
        page.WaitForAssertion(() => Assert.Contains("Nothing is over now.", page.Markup, StringComparison.Ordinal));
        var change = new TaskCompletionSource();
        (_host.GatedPath, _host.Gate) = ("limits", change);

        await page.FindAll("tbody input")[1].InputAsync(new() { Value = "1" });
        var saving = page.Find("form").SubmitAsync();
        page.WaitForAssertion(() => Assert.All(page.FindAll("form input, form button"), x => Assert.True(x.HasAttribute("disabled"))));
        (_host.GatedPath, _host.Gate) = ("expiry", new TaskCompletionSource());
        change.SetResult();

        page.WaitForAssertion(() => Assert.All(page.FindAll(".segments button"), x => Assert.True(x.HasAttribute("disabled"))));
        page.WaitForAssertion(() => Assert.All(page.FindAll("form input, form button"), x => Assert.False(x.HasAttribute("disabled"))));
        Assert.DoesNotContain("Turn it on", page.Markup, StringComparison.Ordinal);
        _host.Gate.SetResult();
        await saving;
        page.WaitForAssertion(() => Assert.All(page.FindAll(".segments button"), x => Assert.False(x.HasAttribute("disabled"))));
        Assert.DoesNotContain("Turn it on", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnlyTheNewestAnswerAboutTheExpiryCounts()
    {
        await SignInAsync(Role.Administrator);
        Answer("expiry", CreateExpiry());
        _host.Answers["PUT limits"] = (HttpStatusCode.NoContent, "");
        var page = Render<LimitsPage>();
        page.WaitForElement(".segments button");
        var first = new TaskCompletionSource();
        (_host.GatedPath, _host.Gate) = ("expiry", first);
        var asking = page.FindAll(".segments button")[2].ClickAsync(new());
        page.WaitForAssertion(() => Assert.True(page.FindAll(".segments button")[2].HasAttribute("disabled")));

        _host.Gate = null;
        await page.FindAll("tbody input")[1].InputAsync(new() { Value = "1" });
        await page.Find("form").SubmitAsync();
        page.WaitForAssertion(() => Assert.False(page.FindAll(".segments button")[2].HasAttribute("disabled")));
        Answer("expiry", CreateExpiry() with { Mode = CheckMode.Off });
        first.SetResult();
        await asking;

        Assert.Contains("The pages say what ends, and nothing else changes.", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Turn it on", page.Markup, StringComparison.Ordinal);
        Assert.False(page.FindAll(".segments button")[2].HasAttribute("disabled"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AChangedRuleReadsTheChecksAgain(bool isOwn)
    {
        await SignInAsync(Role.Administrator);
        var own = CreateOwnRule();
        Answer<IReadOnlyList<RuleStatus>>("rules", [new(RuleKind.LowRisk, CheckMode.Count, 1, 1, null, null)]);
        Answer<IReadOnlyList<OwnRuleInfo>>("rules/own", [own]);
        Answer<IReadOnlyList<FalseAlarmCheckStatus>>("false-alarm-checks", [new(FalseAlarmCheck.UbuntuFixed, CheckMode.On, 96, 0)]);
        _host.Answers["PUT rules/LowRisk"] = _host.Answers[$"PUT rules/own/{own.Id}/mode"] = (HttpStatusCode.NoContent, "");
        var page = Render<RulesPage>();
        page.WaitForAssertion(() => Assert.Equal(6, page.FindAll(".segments button").Count));
        page.WaitForAssertion(() => Assert.Contains("96", page.Find("tbody").TextContent, StringComparison.Ordinal));
        Answer<IReadOnlyList<FalseAlarmCheckStatus>>("false-alarm-checks", [new(FalseAlarmCheck.UbuntuFixed, CheckMode.On, 97, 0)]);

        await page.FindAll(".segments button")[isOwn ? 3 : 0].ClickAsync(new());

        page.WaitForAssertion(() => Assert.Contains("97", page.Find("tbody").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AFailedChangeOfTheExpirySaysWhyAndReadsAgain()
    {
        await SignInAsync(Role.Administrator);
        Answer("expiry", CreateExpiry());
        _host.Answers["PUT expiry"] = (HttpStatusCode.Conflict, """{"reason":"Not now."}""");
        var page = Render<LimitsPage>();
        page.WaitForElement(".segments button");
        _host.Answers.Remove("expiry");

        await page.FindAll(".segments button")[0].ClickAsync(new());

        page.WaitForAssertion(() => Assert.Contains("could not be read", page.Markup, StringComparison.Ordinal));
        Assert.Contains("Not now.", page.Markup, StringComparison.Ordinal);
        Answer("expiry", CreateExpiry());
        await page.FindAll("button").Single(x => x.TextContent == "Try again").ClickAsync(new());
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll(".segments button")));
    }

    [Fact]
    public async Task WithoutTheRisksTheLimitsDoNotAskForTheExpiry()
    {
        await SignInAsync(Permissions.LimitsRead);
        _host.Paths.Clear();

        var page = Render<LimitsPage>();

        page.WaitForAssertion(() => Assert.Equal(13, page.FindAll("tbody tr").Count));
        Assert.DoesNotContain("expiry", _host.Paths);
        Assert.DoesNotContain("What happens when something expires", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeavingWhileTheExpiryIsReadIsQuiet()
    {
        await SignInAsync(Role.Administrator);
        Answer("expiry", CreateExpiry());
        (_host.GatedPath, _host.Gate) = ("expiry", new TaskCompletionSource());
        var page = Render<LimitsPage>();
        page.WaitForAssertion(() => Assert.True(_host.LastToken.CanBeCanceled));

        await DisposeComponentsAsync();

        Assert.True(_host.LastToken.IsCancellationRequested);
    }

    [Fact]
    public async Task TheSummaryShowsTheStateOfEachPage()
    {
        await SignInAsync(Role.Administrator);
        Answer<IReadOnlyList<RuleStatus>>("rules", [new(RuleKind.LowRisk, CheckMode.Count, 1, 1, null, null)]);
        var own = CreateOwnRule() with { Mode = CheckMode.On, IsOn = true };
        Answer<IReadOnlyList<OwnRuleInfo>>("rules/own", [own, own with { HasEnded = true }, own with { Scope = null, Mode = null }]);
        var limits = CreateLimits("", (LimitNames.Expiry, 60));
        Answer("limits", limits with { Limits = [.. limits.Limits.Select(x => x.Name == LimitNames.Key ? x with { IsIgnored = true } : x)] });
        Answer<IReadOnlyList<PluginStatus>>("plugins", [new() { Name = "Invented", Contents = [], State = PluginState.Working }, new() { Name = "Makers", Contents = [], State = PluginState.Failed }, new() { Name = "Dates", Contents = [], State = PluginState.OldData }]);
        var now = DateTimeOffset.UtcNow;
        KeyInfo key = new() { Id = Guid.NewGuid(), Name = "a", Purpose = KeyPurpose.Upload, ExpiresAt = now.AddDays(1), RevokedAt = null, LastUsedAt = null };
        _host.Answers["keys"] = (HttpStatusCode.OK, JsonSerializer.Serialize<IReadOnlyList<KeyInfo>>([key, key with { ExpiresAt = now.AddDays(-1) }, key with { RevokedAt = now }], ApiJsonContext.Default.IReadOnlyListKeyInfo));

        AccountInfo account = new() { Id = Guid.NewGuid(), UserName = "ada", Role = Role.Viewer, IsBlocked = false, IsSetUp = true, LastSignIn = null, Providers = [] };
        _host.Answers["accounts"] = (HttpStatusCode.OK, JsonSerializer.Serialize<IReadOnlyList<AccountInfo>>([account, account with { IsBlocked = true }], ApiJsonContext.Default.IReadOnlyListAccountInfo));
        _host.Answers["audit"] = (HttpStatusCode.OK, JsonSerializer.Serialize(new AuditPage([], 90, false), ApiJsonContext.Default.AuditPage));

        var page = Render<AdministrationPage>();

        page.WaitForAssertion(() => Assert.Equal(["1 on, 1 only counts, 1 ended, 1 cannot be used", "1 differs from the default, 1 with a stored value that does not count", "1 works, 1 has old data, 1 failed", "2 accounts, 1 blocked", "1 active key", "Kept for 90 days"], page.FindAll("tbody td").Select(x => x.TextContent.Trim())));
        Assert.Equal(["plugins", "rules"], page.FindAll(".notice a").Select(x => x.GetAttribute("href")));
    }

    [Theory]
    [InlineData("rules/own", 0)]
    [InlineData("limits", 1)]
    [InlineData("plugins", 2)]
    [InlineData("accounts", 3)]
    [InlineData("keys", 4)]
    [InlineData("audit", 5)]
    public async Task AFailedAnswerDoesNotHideTheRestOfTheSummary(string failed, int row)
    {
        await SignInAsync(Role.Administrator);
        Answer<IReadOnlyList<RuleStatus>>("rules", []);
        Answer<IReadOnlyList<OwnRuleInfo>>("rules/own", []);
        Answer<IReadOnlyList<PluginStatus>>("plugins", []);
        _host.Answers["accounts"] = _host.Answers["keys"] = (HttpStatusCode.OK, "[]");
        _host.Answers["audit"] = (HttpStatusCode.OK, JsonSerializer.Serialize(new AuditPage([], 90, false), ApiJsonContext.Default.AuditPage));
        _host.Answers.Remove(failed);

        var page = Render<AdministrationPage>();

        page.WaitForAssertion(() => Assert.DoesNotContain("Loading", page.Markup, StringComparison.Ordinal));
        Assert.Equal([row], page.FindAll("tbody td").Select((x, i) => (Text: x.TextContent.Trim(), Index: i)).Where(x => x.Text == "Not known").Select(x => x.Index));
    }

    [Fact]
    public async Task TheSummaryAsksOnlyForWhatTheClaimsOpen()
    {
        await SignInAsync(Permissions.AuditRead);
        _host.Paths.Clear();

        var page = Render<AdministrationPage>();

        Assert.Equal(["audit"], page.FindAll("tbody a").Select(x => x.GetAttribute("href")));
        Assert.Equal(["audit"], _host.Paths);
    }

    [Fact]
    public async Task TheMenuShowsOnlyWhatTheClaimsOpen()
    {
        await SignInAsync(Permissions.InventoryRead, Permissions.AuditRead);

        var layout = Render<MainLayout>();

        Assert.Equal(["Search", "Applications", "Containers", "Bundles", "Clusters", "VMs", "Environments"], layout.FindAll("#menu > a").Select(x => x.TextContent));
        Assert.Equal(["Inventory"], layout.FindAll("#menu > p").Select(x => x.TextContent));
        Go("audit");
        layout.WaitForAssertion(() => Assert.Equal(["Summary", "Audit log"], layout.FindAll("#menu > a").Select(x => x.TextContent)));
    }

    [Fact]
    public async Task AMenuWithoutAnAnswerAsksAgainOnTheNextPage()
    {
        await SignInAsync(Role.Viewer);
        var layout = Render<MainLayout>();
        layout.WaitForAssertion(() => Assert.Equal(["Risks", "Inventory"], layout.FindAll("#menu > p").Select(x => x.TextContent)));

        Answer<IReadOnlyList<PlatformLink>>("platforms", [new("kubernetes", "Kubernetes")]);
        Go("vulnerabilities");

        layout.WaitForAssertion(() => Assert.Contains("Platforms", layout.FindAll("#menu > p").Select(x => x.TextContent)));
    }

    [Fact]
    public async Task AMenuWithAMissingPluginAsksAgainOnTheNextPage()
    {
        await SignInAsync(Role.Viewer);
        PlatformLink cloud = new("invented-cloud", "Invented Cloud");
        Answer<IReadOnlyList<PlatformLink>>("platforms", [cloud], "A plugin has not answered yet.");
        var layout = Render<MainLayout>();
        layout.WaitForAssertion(() => Assert.Contains("Invented Cloud", layout.Find("#menu").TextContent, StringComparison.Ordinal));
        Assert.Equal("A plugin has not answered yet.", layout.Find("#menu .missing").TextContent);

        Answer<IReadOnlyList<PlatformLink>>("platforms", [cloud, new("kubernetes", "Kubernetes")]);
        Go("vulnerabilities");

        layout.WaitForAssertion(() => Assert.Contains("Kubernetes", layout.Find("#menu").TextContent, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public void WhatEndedOnADayIsShownWithoutAKnownRelease(int gone, bool isShown)
    {
        var counts = Enum.GetValues<RetirementState>().ToDictionary(x => x, x => x == RetirementState.Gone ? gone : 0);
        Answer("platforms/mixed", new RetirementList { Platform = "Mixed", Counts = counts, Items = [], Use = PlatformUse.Found, NotListed = 0, LowestRelease = null, IsGoneKnown = false });

        var page = Render<PlatformPage>(x => x.Add(p => p.Id, "mixed"));

        page.WaitForAssertion(() => Assert.Contains("No retirement date", page.Markup, StringComparison.Ordinal));
        Assert.Equal(isShown, page.FindAll(".summary button").Any(x => x.TextContent.StartsWith("Retired", StringComparison.Ordinal)));
        Assert.DoesNotContain("keeps running", page.Markup, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("kubernetes", PlatformUse.Nowhere, "", "No active build has the SBOM of a chart, so nothing was checked. This does not mean that your charts can stay as they are. To add a chart, render it with helm template, make its SBOM with vardhall apis, and send it with vardhall upload.", "vardhall apis")]
    [InlineData("kubernetes", PlatformUse.OnlyInOthers, "InUse", "No chart was found in these builds, so nothing was checked here. The list of the containers of an environment has no charts, so a chart is in use only when vardhall link named it. Show all builds", "vardhall link")]
    [InlineData("kubernetes", PlatformUse.OnlyInOthers, "Newest", "No chart was found in these builds, so nothing was checked here. Show all builds", null)]
    [InlineData("kubernetes", PlatformUse.NotKnown, "", "No chart was found in the builds that could be read. The others are not known yet.", null)]
    [InlineData("invented-cloud", PlatformUse.Nowhere, "", "No SBOM of an active build names anything of Invented. This does not mean that the platform retires nothing that you use.", null)]
    [InlineData("invented-cloud", PlatformUse.OnlyInOthers, "InUse", "Nothing of Invented was found in these builds. Show all builds", null)]
    [InlineData("invented-cloud", PlatformUse.NotKnown, "", "Nothing of Invented was found in the builds that could be read. The others are not known yet.", null)]
    public void WhereNothingWasCheckedThePageShowsNoZeros(string platform, PlatformUse found, string use, string expected, string? command)
    {
        var counts = Enum.GetValues<RetirementState>().ToDictionary(x => x, _ => 0);
        Answer($"platforms/{platform}{(use.Length == 0 ? "" : $"?use={use}")}", new RetirementList { Platform = "Invented", Counts = counts, Items = [], Use = found, NotListed = 0, LowestRelease = "1.33", IsGoneKnown = false });
        Go($"platform/{platform}?use={use}");

        var page = Render<PlatformPage>(x => x.Add(p => p.Id, platform));

        page.WaitForAssertion(() => Assert.Equal(expected, string.Join(' ', page.Find(".empty").TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))));
        Assert.Empty(page.FindAll(".summary"));
        Assert.Equal(["Your oldest Invented: 1.33"], page.FindAll(".note").Select(x => x.TextContent));
        Assert.Equal(command != null, page.FindAll(".empty code").Any(x => x.TextContent == command));
        Assert.Equal(platform != "kubernetes", !page.Find(".empty").TextContent.Contains("chart", StringComparison.Ordinal));
        Assert.Equal(found == PlatformUse.OnlyInOthers ? [$"platform/{platform}"] : [], page.FindAll(".empty a").Select(x => x.GetAttribute("href")));
        Assert.Equal(4, page.FindAll(".filters button").Count);
    }

    [Fact]
    public async Task WithoutAPlatformTheMenuHasNoPartForThem()
    {
        await SignInAsync(Role.Viewer);
        Answer<IReadOnlyList<PlatformLink>>("platforms", []);

        Assert.Equal(["Risks", "Inventory"], Render<MainLayout>().FindAll("#menu > p").Select(x => x.TextContent));
    }

    [Fact]
    public void TheMenuOfASmallScreenOpensAndClosesAfterAChoice()
    {
        var layout = Render<MainLayout>();
        Assert.Equal("false", layout.Find(".menu-button").GetAttribute("aria-expanded"));

        layout.Find(".menu-button").Click();
        Assert.Equal("true", layout.Find(".menu-button").GetAttribute("aria-expanded"));
        Assert.True(layout.Find("#menu").ClassList.Contains("open"));

        Go("vulnerabilities");
        layout.WaitForAssertion(() => Assert.False(layout.Find("#menu").ClassList.Contains("open")));
    }

    [Fact]
    public void UnknownSupportDatesAreNotCalledSupported()
    {
        Answer("support?use=InUse&toFix=true&take=50", new SupportList { Counts = null, Items = [], Total = 0, NotCovered = 0, FromDistribution = 0 }, "The support dates of Dates are not known.");

        var page = Render<SupportPage>();

        page.WaitForAssertion(() => Assert.StartsWith("No support dates are known.", page.Find(".empty").TextContent, StringComparison.Ordinal));
        Assert.Contains("not known", page.Find("[role=alert]").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("release lines", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void TheApisPageSaysWhatIsGoneOnlyWhenTheReleaseIsKnown()
    {
        var entry = new RetirementEntry { Name = "policy/v1beta1 PodDisruptionBudget", Search = "PodDisruptionBudget", State = RetirementState.Gone, Deprecated = new("1.21", false), Retired = new("1.25", false), Replacement = "policy/v1", ReplacementSince = new("1.21", false), Link = "https://guide.example.com/#v1-25" };
        var list = new RetirementList
        {
            Platform = "Kubernetes",
            Counts = new Dictionary<RetirementState, int> { [RetirementState.Gone] = 1, [RetirementState.Leaving] = 0, [RetirementState.Deprecated] = 0 },
            Items = [new RetirementSummary { Entry = entry, Environments = 0, Products = [new ProductLink("shop-chart", Guid.NewGuid(), "1.0")], Use = FindingUse.Newest, Newest = NewestState.Affected }],
            Use = PlatformUse.Found,
            NotListed = 2,
            LowestRelease = "1.33",
            IsGoneKnown = true,
        };
        Answer("platforms/kubernetes", list);
        Answer("platforms/kubernetes?use=InUse", list with { Counts = new Dictionary<RetirementState, int> { [RetirementState.Gone] = 0, [RetirementState.Leaving] = 0, [RetirementState.Deprecated] = 0 }, Items = [], LowestRelease = null, IsGoneKnown = false });

        var page = Render<PlatformPage>();

        page.WaitForAssertion(() => Assert.Equal(["All 1", "Retired 1", "Retirement planned 0", "No retirement date 0"], page.FindAll(".summary button").Select(x => x.TextContent)));
        Assert.Equal("search?q=PodDisruptionBudget", page.Find("tbody th a").GetAttribute("href"));
        Assert.Equal("https://guide.example.com/#v1-25", page.Find("tbody .outside").GetAttribute("href"));
        Assert.Equal("Retired in 1.25", page.Find("tbody .badge").TextContent);
        Assert.Equal("Deprecated since 1.21", page.Find("tbody td small").TextContent);
        Assert.Contains("policy/v1, available since 1.21", page.Find("tbody").TextContent, StringComparison.Ordinal);
        Assert.Contains("usually keeps running", page.FindAll(".note")[0].TextContent, StringComparison.Ordinal);

        Go("kubernetes?state=Leaving");
        page.WaitForAssertion(() => Assert.Equal("Nothing here has this state.", page.Find(".empty").TextContent));

        // Without a release, an address that asks for what is gone must not say that nothing is
        Answer("platforms/kubernetes?use=Other", list with { Counts = new Dictionary<RetirementState, int> { [RetirementState.Gone] = 0, [RetirementState.Leaving] = 0, [RetirementState.Deprecated] = 0 }, LowestRelease = null, IsGoneKnown = false });
        Go("kubernetes?use=Other&state=Gone");
        page.WaitForAssertion(() => Assert.Equal(["All 1", "Retirement planned 0", "No retirement date 0"], page.FindAll(".summary button").Select(x => x.TextContent)));
        Assert.Single(page.FindAll("tbody tr"));

        Go("kubernetes?use=InUse");
        page.WaitForAssertion(() => Assert.Contains("--kubernetes-version", page.FindAll(".note")[^1].TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain("Retired", page.Find(".summary").TextContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(RetirementState.Gone, false, "2026-01-01", "Retired after 2026-01-01")]
    [InlineData(RetirementState.Leaving, false, "2028-09-30", "Retires after 2028-09-30")]
    [InlineData(RetirementState.Leaving, true, "2025-01-01", "May be affected after 2025-01-01")]
    [InlineData(RetirementState.Deprecated, true, null, "May be affected")]
    [InlineData(RetirementState.Deprecated, false, null, "No retirement date")]
    public void APlatformWithDaysSaysThemAsDays(RetirementState state, bool isOnlyPossible, string? day, string expected) =>
        Assert.Equal(expected, Text.State(new RetirementEntry { Name = "a", Search = "a", State = state, IsOnlyPossible = isOnlyPossible, Retired = day == null ? null : new(day, true) }));

    [Fact]
    public void TheSupportPageShowsBothDatesAndWhatHasNone()
    {
        Answer("support?use=InUse&toFix=true&take=50", new SupportList
        {
            Counts = new Dictionary<SupportState, int> { [SupportState.Ended] = 1, [SupportState.EndsSoon] = 0, [SupportState.NotKnown] = 1, [SupportState.Supported] = 0 },
            Items = [CreateSupport() with { PolicyLink = "https://quill.example.com/support", SourceLink = "https://dates.example.com/quill" }, CreateSupport() with { Line = null, SourceLink = "https://www.dates.example.com/quill", Name = "Quill", Versions = [""], State = SupportState.NotKnown, LastDay = null, ExtendedLastDay = null }],
            Total = 2,
            NotCovered = 1200,
            FromDistribution = 1,
            DatesFrom = _readAt,
        });

        var page = Render<SupportPage>();

        page.WaitForAssertion(() => Assert.Equal(["Ended 2025-12-31", "Not known"], page.FindAll("tbody td:nth-child(2) .badge").Select(x => x.TextContent)));
        Assert.Equal(["support-line?product=quill&line=1%2B", "support-line?product=quill&version="], page.FindAll("tbody .name a").Select(x => x.GetAttribute("href")));
        Assert.Equal(["https://quill.example.com/support", "https://www.dates.example.com/quill"], page.FindAll("tbody td .outside").Select(x => x.GetAttribute("href")));
        Assert.StartsWith("dates.example.com", page.FindAll("tbody td .outside")[1].TextContent, StringComparison.Ordinal);
        Assert.Contains("Version 1.0, 1.5. Extended support, when you have it: 2028-12-31", page.Markup, StringComparison.Ordinal);
        Assert.Contains("The SBOM has no version", page.Markup, StringComparison.Ordinal);
        Assert.Contains("1,200 other components have no published support dates.", page.Find(".note").TextContent, StringComparison.Ordinal);
        Assert.Contains("1 package of a Linux distribution is left out", page.Find(".note").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void TheEndOfLifePageStartsWithWhatNeedsToBeFixed()
    {
        var none = new SupportList { Counts = Enum.GetValues<SupportState>().ToDictionary(x => x, x => x == SupportState.NotKnown ? 2 : 0), Items = [], Total = 0, NotCovered = 0, FromDistribution = 0 };
        Answer("support?use=InUse&toFix=true&take=50", none);
        Answer("support?use=InUse&take=50", none with { Items = [CreateSupport() with { LastDay = null, Source = "Invented dates" }], Total = 1 });
        Answer("support?use=InUse&state=NotKnown&take=50", none);

        var page = Render<SupportPage>();

        page.WaitForAssertion(() => Assert.StartsWith("Nothing here is known to have ended", page.Find(".empty").TextContent.Trim(), StringComparison.Ordinal));
        Assert.Contains("For 2 release lines, that is not known.", page.Find(".empty").TextContent, StringComparison.Ordinal);
        Assert.Equal(["In use", "To fix"], page.FindAll("[aria-pressed=true]").Select(x => x.TextContent));

        Go(page.Find(".empty a").GetAttribute("href")!);
        page.WaitForAssertion(() => Assert.Equal("Discontinued", page.Find("tbody td .badge").TextContent));
        Assert.Equal("according to Invented dates", page.Find("tbody td small").TextContent);

        Go("support?state=notknown");
        page.WaitForAssertion(() => Assert.Equal(["In use", "Not known"], page.FindAll("[aria-pressed=true]").Select(x => x.TextContent)));
    }

    [Theory]
    [InlineData(Role.Viewer, false)]
    [InlineData(Role.Editor, true)]
    public async Task AnExceptionIsMadeForTheEnvironmentsWithoutOne(Role role, bool isShown)
    {
        const string Address = "support-line?product=quill&line=1%2B";
        await SignInAsync(role);
        var line = CreateLine() with { Usage = [CreateUsage("east"), CreateUsage("west")], ToleratedIn = ["east"], Exceptions = [CreateException()] };
        Answer(Address, line);
        Go(Address);
        var page = Render<SupportLinePage>(x => x.Add(p => p.TabId, "exceptions"));

        page.WaitForAssertion(() => Assert.Contains("1 of 2 environments has an exception. It is open in the others.", page.Markup, StringComparison.Ordinal));
        Assert.Contains("Tolerated in 1 of 2 environments", page.Markup, StringComparison.Ordinal);
        Assert.Contains("Until 2026-06-30", page.Markup, StringComparison.Ordinal);
        Assert.Equal(isShown, page.FindAll("form").Count == 1);
        Assert.Equal(isShown ? ["Review", "End it", "Save"] : [], page.FindAll(".card button:not(.help)").Select(x => x.TextContent));
        if (!isShown)
        {
            return;
        }

        Assert.Equal(["west", "Everywhere, also in the newest builds and in later environments"], page.FindAll("fieldset label").Select(x => x.TextContent.Trim()));
        _host.Answers["exceptions"] = (HttpStatusCode.OK, """{"step":"Done"}""");
        await page.Find("fieldset input").ChangeAsync(new ChangeEventArgs { Value = true });
        await page.FindAll("form > label > input")[1].ChangeAsync(new ChangeEventArgs { Value = "Ada" });
        await page.Find("form textarea").ChangeAsync(new ChangeEventArgs { Value = "none" });
        await page.Find("form").SubmitAsync();

        page.WaitForAssertion(() => Assert.Contains("The exception counts now.", page.Markup, StringComparison.Ordinal));
        var sent = JsonSerializer.Deserialize(_host.Bodies.Single(), ApiJsonContext.Default.ExceptionRequest)!;
        Assert.Equal(("quill", "1+", false, "Ada", "none"), (sent.Product, sent.Line, sent.IsEverywhere, sent.Responsible, sent.Measures));
        Assert.Equal(["west"], sent.Environments);
    }

    [Theory]
    [InlineData("2027-05-31", false, null, "2027-05-31", "")]
    [InlineData("2027-05-31", false, "2027-06-01", "2027-06-01", "ends on 2027-05-31")]
    [InlineData("2020-05-31", false, null, null, "ended on 2020-05-31")]
    [InlineData(null, false, null, null, "No source says when")]
    [InlineData(null, true, null, null, "has ended, and the day is not known")]
    public async Task TheLastDayOfPaidSupportIsFilledInAndALaterOneGetsAWarning(string? extended, bool hasEnded, string? chosen, string? expected, string warning)
    {
        const string Address = "support-line?product=quill&line=1%2B";
        await SignInAsync(Role.Editor);
        Answer(Address, CreateLine() with { Usage = [CreateUsage("east")], Extended = (extended == null) && !hasEnded ? null : new SupportPeriod(extended == null ? null : DateOnly.Parse(extended, CultureInfo.InvariantCulture), hasEnded) });
        Go(Address);
        var page = Render<SupportLinePage>(x => x.Add(p => p.TabId, "exceptions"));
        page.WaitForAssertion(() => Assert.Single(page.FindAll("form")));
        if (chosen != null)
        {
            await page.FindAll("form input[type=date]")[0].ChangeAsync(new ChangeEventArgs { Value = chosen });
        }

        await page.Find("form select").ChangeAsync(new ChangeEventArgs { Value = nameof(ExceptionCause.ExtendedSupport) });

        Assert.Equal(expected ?? "", page.FindAll("form input[type=date]")[0].GetAttribute("value") ?? "");
        Assert.Equal(warning.Length > 0, page.FindAll("form .notice, form .note").Count == 1);
        Assert.Contains(warning, page.Find("form").TextContent, StringComparison.Ordinal);

        // Another cause has nothing to do with that day, but a day that somebody chose stays
        await page.Find("form select").ChangeAsync(new ChangeEventArgs { Value = nameof(ExceptionCause.NoReplacement) });
        Assert.Equal(chosen ?? "", page.FindAll("form input[type=date]")[0].GetAttribute("value") ?? "");
    }

    [Fact]
    public void ABuildDoesNotCountWhatIsTolerated()
    {
        var row = new BuildSupportRow { Product = "quill", Line = "1", Name = "Quill 1", Version = "1.0", State = SupportState.Ended };
        var rows = new[] { row with { Tolerated = new ExceptionMark(ExceptionCause.Obligation, new DateOnly(2026, 6, 30)), IsOpenForNext = true }, row with { Name = "Ink 3", OpenIn = ["west"] } };
        var build = new BuildDetail { Build = _orders, IsLatest = false, Lines = [], IsClosed = false, Environments = ["east", "west"], Contents = [], Bundles = [], Related = [], Components = [], OpenFindings = 0, Support = new BuildSupport { Rows = rows, NotCovered = 0 } };
        Answer($"builds/{_orders.Id}", build);

        var page = Render<BuildPage>(x => x.Add(p => p.Id, _orders.Id!.Value));

        page.WaitForAssertion(() => Assert.Equal("1", page.FindAll(".tiles dd")[1].TextContent));
        Assert.Contains("No exception in west", Assert.Single(page.FindAll(".wide-column li")).TextContent, StringComparison.Ordinal);
        Assert.Contains("Not counted: 1 tolerated entry", page.Markup, StringComparison.Ordinal);

        page.Render(x => x.Add(p => p.TabId, "end-of-life"));
        Assert.Contains("Tolerated until 2026-06-30", page.FindAll("tbody tr")[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("Still open for the next delivery", page.FindAll("tbody tr")[0].TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void AnExceptionThatNobodyNeedsIsStillListed()
    {
        Answer<IReadOnlyList<ExceptionInfo>>("exceptions", [CreateException() with { HasPage = true }, CreateException() with { Name = "Ink 3", IsNeeded = false }]);

        var page = Render<ExceptionsPage>();

        // Its release line has no page any more
        page.WaitForAssertion(() => Assert.Equal(["Quill 1"], page.FindAll("tbody th a").Select(x => x.TextContent)));
        Assert.Contains("No longer needed", page.FindAll("tbody tr")[1].TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll("tbody button"));
    }

    [Theory]
    [InlineData(CheckMode.On, "3 vulnerabilities in use are set aside, and 5 in all builds.")]
    [InlineData(CheckMode.Count, "3 vulnerabilities in use would be set aside, and 5 in all builds.")]
    [InlineData(CheckMode.Off, "It changes nothing.")]
    public async Task TheRuleSaysWhatItSetsAside(CheckMode mode, string expected)
    {
        await SignInAsync(Role.Viewer);
        Answer<IReadOnlyList<RuleStatus>>("rules", [new(RuleKind.LowRisk, mode, mode == CheckMode.Off ? null : 5, mode == CheckMode.Off ? null : 3, "ada", _readAt) { MissingValues = mode == CheckMode.Off ? 0 : 2 }]);

        var page = Render<RulesPage>();

        string GetText() => string.Join(' ', page.Find("main, section").TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        page.WaitForAssertion(() => Assert.Contains(expected, GetText(), StringComparison.Ordinal));
        Assert.Equal(mode != CheckMode.Off, GetText().Contains("2 vulnerabilities of low or medium severity stay open", StringComparison.Ordinal));
        Assert.Equal(mode == CheckMode.Count, page.FindAll("a[href='vulnerabilities?use=InUse&wouldSetAside=true']").Count == 1);
        Assert.Equal(mode == CheckMode.On, page.FindAll("a[href='vulnerabilities?use=InUse&setAside=true']").Count == 1);
        Assert.Contains("Set by ada", GetText(), StringComparison.Ordinal);
        Assert.Empty(page.FindAll("[aria-label='What the rule does'] button"));
    }

    [Theory]
    [InlineData(true, true, false, "It is not in the list of the open ones")]
    [InlineData(true, false, false, "It is set aside in some of the builds. In the others it is open.")]
    [InlineData(false, false, true, "The rule only counts now, so this stays open.")]
    public void AVulnerabilitySaysWhatTheRuleDoesWithIt(bool isSetAside, bool isOtherClosed, bool isOnlyCounting, string expected)
    {
        ShowFinding(CreateDetail() with
        {
            Summary = CreateFinding() with { Rules = [new("Kernel headers", "No kernel runs", RuleEffect.SetAside, isOnlyCounting)] },
            Builds = [new FindingBuild(_orders, false, IsSetAside: isSetAside), new FindingBuild(_orders with { Id = Guid.NewGuid() }, isOtherClosed)],
        });

        var page = Render<FindingPage>();

        page.WaitForAssertion(() => Assert.Contains(expected, page.Markup, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true, "Only a decision closes it")]
    [InlineData(false, "So no rule sets it aside.")]
    public void AVulnerabilitySaysWhyAnOldAttackKeepsItOpen(bool isDecided, string expected)
    {
        ShowFinding(CreateDetail() with { IsKeptOpen = isDecided, IsKeptFromRule = !isDecided });

        var page = Render<FindingPage>(x => x.Add(p => p.TabId, "decisions"));

        page.WaitForAssertion(() => Assert.Contains(expected, page.Find(".notice").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ThePagesNameTheLimitsOfThisInstance()
    {
        UseLimits((LimitNames.Expiry, 60), (LimitNames.ExpiryWarning, 12), (LimitNames.SupportEndsSoon, 1));
        Answer("expiry", CreateExpiry());
        Answer("support?use=InUse&toFix=true&take=50", new SupportList { Counts = Enum.GetValues<SupportState>().ToDictionary(x => x, _ => 0), Items = [], Total = 0, NotCovered = 0, FromDistribution = 0 });

        await SignInAsync(Role.Viewer);
        var expiry = Render<ExpiryPage>();
        expiry.WaitForAssertion(() => Assert.Contains("An upload counts for 60 days", expiry.Markup, StringComparison.Ordinal));
        Assert.Contains("No report ends in the next 12 days.", expiry.Markup, StringComparison.Ordinal);
        var support = Render<SupportPage>();
        support.WaitForAssertion(() => Assert.Contains("in the next 1 day.", support.Markup, StringComparison.Ordinal));
        Assert.Contains("Ends in 1 day:", support.Markup, StringComparison.Ordinal);
        Answer("support-line?product=quill&line=1%2B", CreateLine() with { Summary = CreateLine().Summary with { State = SupportState.EndsSoon } });
        Go("support-line?product=quill&line=1%2B");
        var line = Render<SupportLinePage>();
        line.WaitForAssertion(() => Assert.Contains("Security fixes end within 1 day.", line.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public async Task APageNeverShowsADefaultInsteadOfALimitThatItCouldNotRead()
    {
        var limits = new LimitTexts(new HttpClient(_host, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") });
        _host.Answers.Remove("limits");
        await limits.LoadAsync();

        Assert.True(limits.IsAnswered);
        Assert.Equal("some days (the limit could not be read)", limits.Days(LimitNames.Expiry));

        // The next page asks again
        UseLimits();
        await limits.LoadAsync();
        Assert.Equal("30 days", limits.Days(LimitNames.Expiry));
    }

    [Fact]
    public async Task ThePagesAboutVulnerabilitiesNameTheLimitsOfThisInstance()
    {
        await SignInAsync(Role.Editor);
        UseLimits((LimitNames.UrgentLikelihood, 12.5m), (LimitNames.SevereLikelihood, 3), (LimitNames.LowRiskLikelihood, 2.25m), (LimitNames.RuleSourceAge, 1));
        ShowOwnRules();
        Answer<IReadOnlyList<RuleStatus>>("rules", [new(RuleKind.LowRisk, CheckMode.On, null, null, null, null)]);
        Answer("vulnerabilities?use=InUse&take=50", new FindingList { Counts = CreateCounts(), Items = [], Total = 0 });

        var rules = Render<RulesPage>();
        rules.WaitForAssertion(() => Assert.Contains("a likelihood below 2.25 %", Plain(rules.Markup), StringComparison.Ordinal));
        Assert.Contains("its last answer is older than 1 day,", rules.Markup, StringComparison.Ordinal);
        await rules.FindAll("button").Single(x => x.TextContent == "New rule").ClickAsync(new());
        Assert.Contains("Less than 12.5, such as 0.5.", rules.Find("form").TextContent, StringComparison.Ordinal);
        UseLimits((LimitNames.UrgentLikelihood, 0.5m), (LimitNames.LowRiskLikelihood, 0.5m), (LimitNames.SevereLikelihood, 0.5m));
        rules.WaitForAssertion(() => Assert.Contains("Less than 0.5, such as 0.25.", rules.Find("form").TextContent, StringComparison.Ordinal));
        UseLimits((LimitNames.UrgentLikelihood, 12.5m), (LimitNames.SevereLikelihood, 3));

        var findings = Render<FindingsPage>();
        findings.WaitForAssertion(() => Assert.Contains(findings.FindComponents<Loaded<FindingList>>(), x => x.Instance.Help != null));
        var help = Plain(findings.FindComponent<Loaded<FindingList>>().Instance.Help!);
        Assert.Contains("12.5 % or more, or 3 % or more when it is high or critical", help, StringComparison.Ordinal);
        Assert.Contains("have a likelihood of 12.5 % or more", help, StringComparison.Ordinal);
        Assert.Contains("\"Look again\"", help, StringComparison.Ordinal);

        static string Plain(string text) => text.Replace("&nbsp;", " ", StringComparison.Ordinal).Replace('\u00a0', ' ');
    }

    [Fact]
    public void APageNamesALimitThatBecomesKnownLater()
    {
        _host.Answers.Remove("limits");
        var limits = new LimitTexts(new HttpClient(_host, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") });
        _ = limits.LoadAsync();
        Services.AddSingleton(limits);
        Answer("expiry", CreateExpiry());
        var page = Render<ExpiryPage>();
        page.WaitForAssertion(() => Assert.Contains("An upload counts for some days (the limit could not be read)", page.Markup, StringComparison.Ordinal));

        Answer("limits", new LimitList("", InstanceLimits.Default.All));
        _ = limits.LoadAsync();

        page.WaitForAssertion(() => Assert.Contains("An upload counts for 30 days", page.Markup, StringComparison.Ordinal));
    }

    /// <summary>The first page gets the focus on its heading only when the heading is there at once.</summary>
    [Fact]
    public void ThePagesWaitForTheLimits()
    {
        var limits = new LimitTexts(new HttpClient(_host, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") });
        Services.AddSingleton(limits);
        _host.Gate = new TaskCompletionSource();
        var page = Render<LimitsFirst>(x => x.AddChildContent("<h1>Overview</h1>"));
        Assert.Empty(page.FindAll("h1"));

        _host.Gate.SetResult();

        page.WaitForAssertion(() => Assert.Single(page.FindAll("h1")));
    }

    /// <summary>Otherwise the next click would overwrite what somebody else did.</summary>
    [Fact]
    public async Task WhatSomebodyElseSavedReplacesWhatWasTyped()
    {
        await SignInAsync(Role.Administrator);
        var page = Render<LimitsPage>();
        page.WaitForAssertion(() => Assert.Equal(13, page.FindAll("input").Count));
        page.FindAll("button").Single(x => x.TextContent == "Fill in the defaults").Click();
        page.FindAll("input")[0].Input("60");
        _host.Answers["PUT limits"] = (HttpStatusCode.Conflict, """{"reason":"Somebody else changed the limits."}""");
        Answer("limits", CreateLimits("b", (LimitNames.Expiry, 90), (LimitNames.SupportEndsSoon, 180)));

        await page.Find("form").SubmitAsync();

        page.WaitForAssertion(() => Assert.Equal(["90", "7", "30", "180"], page.FindAll("input").Take(4).Select(x => x.GetAttribute("value"))));
        Assert.Contains("Somebody else changed the limits.", page.Find("[role=alert]").TextContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("3000000000")]
    [InlineData("-3000000000")]
    [InlineData("60.5")]
    public async Task AStrangeNumberDoesNotStopThePage(string text)
    {
        await SignInAsync(Role.Administrator);
        var page = Render<LimitsPage>();
        page.WaitForAssertion(() => Assert.Equal(13, page.FindAll("input").Count));

        page.FindAll("input")[text.StartsWith('-') ? 3 : 0].Input(text);

        Assert.Contains($"({text} days, default", page.Find(".card-foot .notice").TextContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1,000")]
    [InlineData("1.000")]
    public async Task ASignForThousandsIsNotAPoint(string text)
    {
        await SignInAsync(Role.Administrator);
        var page = Render<LimitsPage>();
        page.WaitForAssertion(() => Assert.Equal(13, page.FindAll("input").Count));

        page.FindAll("input")[0].Input(text);
        await page.Find("form").SubmitAsync();

        Assert.Contains("without a sign for thousands", page.Find("[role=alert]").TextContent, StringComparison.Ordinal);
        Assert.Empty(_host.Bodies);
    }

    [Theory]
    [InlineData(Role.Viewer)]
    [InlineData(Role.Editor)]
    [InlineData(Role.Administrator)]
    public async Task ThePageOfTheLimitsMarksWhatIsLessStrict(Role role)
    {
        await SignInAsync(role);
        UseLimits((LimitNames.Expiry, 200), (LimitNames.SupportEndsSoon, 180));

        var page = Render<LimitsPage>();

        page.WaitForAssertion(() => Assert.Equal(13, page.FindAll("tbody tr").Count));
        Assert.Equal([LimitNames.Expiry], page.FindAll("tbody tr").Where(x => x.TextContent.Contains("Less strict", StringComparison.Ordinal)).Select(x => x.QuerySelector("code")!.TextContent));
        Assert.Equal((role == Role.Administrator ? 13 : 0, role == Role.Administrator ? 2 : 0), (page.FindAll("input").Count, page.FindAll("form button.button").Count));
        Assert.Contains("7 to 365 days", page.FindAll("tbody tr")[0].TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAdministratorReadsWhatIsLessStrictBeforeSaving()
    {
        await SignInAsync(Role.Administrator);
        var page = Render<LimitsPage>();
        page.WaitForAssertion(() => Assert.Equal(13, page.FindAll("input").Count));

        page.FindAll("input")[0].Input("60");
        page.FindAll("input")[3].Input("180");
        Assert.Contains("Expiry (60 days, default 30 days).", page.Find(".card-foot .notice").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("Support ends soon", page.Find(".card-foot .notice").TextContent, StringComparison.Ordinal);

        page.FindAll("input")[4].Input("many");
        await page.Find("form").SubmitAsync();
        Assert.Contains("\"many\" is no number", page.Find("[role=alert]").TextContent, StringComparison.Ordinal);
        Assert.Empty(_host.Bodies);

        page.FindAll("input")[4].Input("50");
        await page.Find("form").SubmitAsync();
        Assert.Equal("""{"version":"","limits":{"expiry-days":60,"support-ends-soon-days":180}}""", Assert.Single(_host.Bodies));
    }

    [Fact]
    public async Task ARuleIsWrittenWithItsPreview()
    {
        await SignInAsync(Role.Editor);
        Answer<IReadOnlyList<RuleStatus>>("rules", []);
        Answer<IReadOnlyList<OwnRuleInfo>>("rules/own", []);
        Answer("products", new ProductList { Applications = [], Containers = [CreateProduct("registry.example/shop")], Bundles = [] });
        _host.Answers["rules/own/preview"] = (HttpStatusCode.OK, JsonSerializer.Serialize(new RuleCounts(1200, 1, 3, [new("CVE-2026-1", "pkg:deb/ubuntu/quill@1")]), ApiJsonContext.Default.RuleCounts));
        var page = Render<RulesPage>();
        page.WaitForAssertion(() => Assert.Contains(page.FindAll("button"), x => x.TextContent == "New rule"));
        await Click("New rule");

        // Nothing is sent while something is missing, and each field says why
        await Click("Save");
        Assert.Equal(["The name is missing.", "The reason is missing.", "Say more than the severity: a likelihood, a kind or a name of the component.", "Choose either everywhere or some products."], page.FindAll("form .problem").Select(x => x.TextContent));
        Assert.Empty(_host.Bodies);

        await page.FindAll("form input")[0].ChangeAsync(new ChangeEventArgs { Value = "Kernel headers" });
        await page.FindAll("form textarea")[0].ChangeAsync(new ChangeEventArgs { Value = "No kernel runs in a container" });
        await page.FindAll("form textarea")[2].ChangeAsync(new ChangeEventArgs { Value = "linux-*\r\n\r\n quill " });
        await page.FindAll("form select")[2].ChangeAsync(new ChangeEventArgs { Value = "Products" });
        await page.Find("input[list]").ChangeAsync(new ChangeEventArgs { Value = "shop" });
        await Click("Add");
        Assert.Contains("There is no product", page.Markup, StringComparison.Ordinal);
        await page.Find("input[list]").ChangeAsync(new ChangeEventArgs { Value = "registry.example/shop (container)" });
        await Click("Add");
        await Click("Show what it matches");

        page.WaitForAssertion(() => Assert.Contains("1,200 vulnerabilities would be set aside, and 1 of them is in use. New vulnerabilities will match too.", page.Markup, StringComparison.Ordinal));
        Assert.Contains("3 more could match", page.Markup, StringComparison.Ordinal);
        // A number about other conditions would be wrong
        await page.FindAll("form select")[1].ChangeAsync(new ChangeEventArgs { Value = "Low" });
        await page.Find("form").TriggerEventAsync("oninput", new ChangeEventArgs());
        Assert.DoesNotContain("would be set aside", page.Find("form").TextContent, StringComparison.Ordinal);

        _host.Answers["rules/own"] = (HttpStatusCode.OK, JsonSerializer.Serialize(new Answer<IReadOnlyList<OwnRuleInfo>> { ReadAt = _readAt, Problems = [], Content = [CreateOwnRule()] }, ApiJsonContext.Default.AnswerIReadOnlyListOwnRuleInfo));
        await Click("Save");
        page.WaitForAssertion(() => Assert.Contains("The rule is saved, and only counts.", page.Markup, StringComparison.Ordinal));
        Assert.Empty(page.FindAll("form"));
        var sent = JsonSerializer.Deserialize(_host.Bodies.Last(), ApiJsonContext.Default.OwnRuleRequest)!;
        Assert.Equal(("Kernel headers", "No kernel runs in a container", null), (sent.Name, sent.Reason, sent.Version));
        Assert.Equal((RuleEffect.SetAside, Severity.Low, false), (sent.Scope.Effect, sent.Scope.HighestSeverity, sent.Scope.IsEverywhere));
        Assert.Equal(["linux-*", "quill"], sent.Scope.ComponentNames);
        Assert.Equal(new ProductName { Kind = BuildKind.Container, Name = "registry.example/shop" }, Assert.Single(sent.Scope.Products!));

        Task Click(string text) => page.FindAll("button").Single(x => x.TextContent == text).ClickAsync(new());
    }

    /// <summary>A value that is left out would make the rule match more than somebody wrote.</summary>
    [Fact]
    public async Task WhatCannotBeReadIsNotLeftOut()
    {
        await SignInAsync(Role.Editor);
        Answer("products", new ProductList { Applications = [], Containers = [CreateProduct("first"), CreateProduct("second")], Bundles = [] });
        List<OwnRuleRequest> saved = [];
        var page = Render<RuleForm>(x => x
            .Add(p => p.Rule, CreateOwnRule() with { Scope = CreateOwnRule().Scope! with { IsEverywhere = false, Products = [new() { Kind = BuildKind.Container, Name = "first" }] } })
            .Add(p => p.Save, request => { saved.Add(request); return Task.CompletedTask; })
            .Add(p => p.Cancel, () => { }));

        await page.Find("input[inputmode]").ChangeAsync(new ChangeEventArgs { Value = "0..5" });
        await page.Find("form").SubmitAsync();
        Assert.Contains("is no number", page.Find(".problem").TextContent, StringComparison.Ordinal);
        await page.Find("input[inputmode]").ChangeAsync(new ChangeEventArgs { Value = "0,5" });
        // Typed, and never added with the button
        await page.Find("input[list]").ChangeAsync(new ChangeEventArgs { Value = "third (container)" });
        await page.Find("form").SubmitAsync();
        Assert.Contains("There is no product", page.Find(".problem").TextContent, StringComparison.Ordinal);
        Assert.Empty(saved);
        await page.Find("input[list]").ChangeAsync(new ChangeEventArgs { Value = "second (container)" });
        await page.Find("form").SubmitAsync();

        var scope = Assert.Single(saved).Scope;
        Assert.Equal(0.5, scope.LikelihoodBelowPercent);
        Assert.Equal(["first", "second"], scope.Products!.Select(x => x.Name));
    }

    [Fact]
    public async Task WhatWasTypedStaysWhileTheHostIsAway()
    {
        await SignInAsync(Role.Editor);
        ShowOwnRules(CreateOwnRule());
        var page = Render<RulesPage>();
        page.WaitForAssertion(() => Assert.Contains(page.FindAll("button"), x => x.TextContent == "Change"));
        await page.FindAll("button").Single(x => x.TextContent == "Change").ClickAsync(new());
        await page.Find("form textarea").ChangeAsync(new ChangeEventArgs { Value = "A long reason" });
        foreach (var address in new[] { "rules/own", $"rules/own/{CreateOwnRule().Id}" })
        {
            _host.Answers[address] = (HttpStatusCode.ServiceUnavailable, """{"reason":"The hub starts again."}""");
        }

        await page.Find("form").SubmitAsync();

        page.WaitForAssertion(() => Assert.Contains("These rules could not be read.", page.Markup, StringComparison.Ordinal));
        Assert.Equal("A long reason", page.Find("form textarea").GetAttribute("value"));
        // Old numbers would look like new ones
        await page.FindAll("button").Single(x => x.TextContent == "Cancel").ClickAsync(new());
        Assert.DoesNotContain("would be set aside", page.Markup, StringComparison.Ordinal);
        ShowOwnRules(CreateOwnRule());
        await page.FindAll("button").Single(x => x.TextContent == "Try again").ClickAsync(new());
        page.WaitForAssertion(() => Assert.Contains("2 vulnerabilities would be set aside", page.Markup, StringComparison.Ordinal));
    }

    /// <summary>The form has the text of an old version. Sending it with the new one would overwrite what somebody else did.</summary>
    [Fact]
    public async Task TryingAgainDoesNotGiveAnOldFormTheNewVersion()
    {
        await SignInAsync(Role.Editor);
        var rule = CreateOwnRule();
        ShowOwnRules(rule);
        var page = Render<RulesPage>();
        page.WaitForAssertion(() => Assert.Contains(page.FindAll("button"), x => x.TextContent == "Change"));
        await page.FindAll("button").Single(x => x.TextContent == "Change").ClickAsync(new());
        foreach (var address in new[] { "rules/own", $"rules/own/{rule.Id}" })
        {
            _host.Answers[address] = (HttpStatusCode.ServiceUnavailable, """{"reason":"The hub starts again."}""");
        }

        await page.Find("form").SubmitAsync();
        page.WaitForAssertion(() => Assert.Contains(page.FindAll("button"), x => x.TextContent == "Try again"));
        Assert.Single(page.FindAll("form"));
        ShowOwnRules(rule with { Version = 8, Scope = rule.Scope! with { ComponentNames = ["linux-libc-*"] } });
        await page.FindAll("button").Single(x => x.TextContent == "Try again").ClickAsync(new());

        page.WaitForAssertion(() => Assert.Contains("Somebody else changed or deleted this rule.", page.Markup, StringComparison.Ordinal));
        Assert.Empty(page.FindAll("form"));
        Assert.Contains("linux-libc-*", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFormStaysWhenTheRestOfThePageCannotBeReadAgain()
    {
        await SignInAsync(Role.Administrator);
        Answer<IReadOnlyList<RuleStatus>>("rules", [new(RuleKind.LowRisk, CheckMode.Off, null, null, null, null)]);
        Answer<IReadOnlyList<OwnRuleInfo>>("rules/own", [CreateOwnRule()]);
        _host.Answers["rules/LowRisk"] = (HttpStatusCode.OK, """{"step":"Done"}""");
        var page = Render<RulesPage>();
        page.WaitForAssertion(() => Assert.Contains(page.FindAll("button"), x => x.TextContent == "New rule"));
        page.WaitForAssertion(() => Assert.Equal(3, page.FindAll("[aria-label='What the rule does'] button").Count));
        await page.FindAll("button").Single(x => x.TextContent == "New rule").ClickAsync(new());
        await page.Find("form textarea").ChangeAsync(new ChangeEventArgs { Value = "A long reason" });
        _host.Answers["rules"] = (HttpStatusCode.ServiceUnavailable, """{"reason":"The hub starts again."}""");
        // The numbers of both parts belong to the same time
        Answer<IReadOnlyList<OwnRuleInfo>>("rules/own", [CreateOwnRule() with { Counts = new RuleCounts(5, 1, 0, []) }]);

        await page.FindAll("[aria-label='What the rule does'] button")[1].ClickAsync(new());

        page.WaitForAssertion(() => Assert.Contains("5 vulnerabilities would be set aside", page.Markup, StringComparison.Ordinal));
        Assert.Contains("This page has no data", page.Markup, StringComparison.Ordinal);
        Assert.Equal("A long reason", page.Find("form textarea").GetAttribute("value"));
    }

    [Fact]
    public async Task TryingAgainReadsTheOwnRulesToo()
    {
        await SignInAsync(Role.Editor);
        ShowOwnRules(CreateOwnRule());
        _host.Answers["rules"] = (HttpStatusCode.ServiceUnavailable, """{"reason":"The hub starts again."}""");
        var page = Render<RulesPage>();
        page.WaitForAssertion(() => Assert.Contains("2 vulnerabilities would be set aside", page.Markup, StringComparison.Ordinal));
        Answer<IReadOnlyList<RuleStatus>>("rules", []);
        Answer<IReadOnlyList<OwnRuleInfo>>("rules/own", [CreateOwnRule() with { Counts = new RuleCounts(5, 1, 0, []) }]);

        await page.FindAll("button").Single(x => x.TextContent == "Try again").ClickAsync(new());

        page.WaitForAssertion(() => Assert.Contains("5 vulnerabilities would be set aside", page.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public async Task SomebodyCanLeaveDuringAChange()
    {
        await SignInAsync(Role.Administrator);
        ShowOwnRules(CreateOwnRule());
        var part = Render<OwnRules>();

        part.Instance.Dispose();

        Assert.Null(await Record.ExceptionAsync(() => part.InvokeAsync(part.Instance.ReloadAsync)));
    }

    [Theory]
    [InlineData(0.00005, "0.00005")]
    [InlineData(0.7, "0.7")]
    [InlineData(9.0, "9")]
    public void AShareIsWrittenAsPeopleDo(double value, string expected) => Assert.Equal(expected, Text.Percent(value));

    [Fact]
    public async Task ThePageIsReadAgainAfterAChange()
    {
        await SignInAsync(Role.Administrator);
        var rule = CreateOwnRule() with { Scope = null, Counts = null, IsOn = true };
        Answer<IReadOnlyList<RuleStatus>>("rules", [], "This version of Vardhall cannot use every rule that is on.");
        Answer<IReadOnlyList<OwnRuleInfo>>("rules/own", [rule]);
        _host.Answers[$"rules/own/{rule.Id}?version=7"] = (HttpStatusCode.OK, """{"step":"Done"}""");
        var page = Render<RulesPage>();
        page.WaitForAssertion(() => Assert.Contains(page.FindAll("button"), x => x.TextContent == "Delete"));
        await page.FindAll("button").Single(x => x.TextContent == "Delete").ClickAsync(new());
        ShowOwnRules();

        await page.FindAll("button").Single(x => x.TextContent == "Delete it for good").ClickAsync(new());

        page.WaitForAssertion(() => Assert.DoesNotContain("cannot use every rule", page.Markup, StringComparison.Ordinal));
        Assert.Contains("The rule is deleted.", page.Markup, StringComparison.Ordinal);
    }

    /// <summary>The form opens with medium, so nobody sets aside more without choosing it.</summary>
    [Fact]
    public async Task TheFormOpensWithTheCarefulChoice()
    {
        await SignInAsync(Role.Editor);
        var page = Render<RuleForm>(x => x.Add(p => p.Save, _ => Task.CompletedTask).Add(p => p.Cancel, () => { }));

        Assert.Equal(["SetAside", "Medium", ""], page.FindAll("select").Select(x => ((AngleSharp.Html.Dom.IHtmlSelectElement)x).Value));
    }

    [Theory]
    [InlineData(Role.Viewer, false)]
    [InlineData(Role.Editor, true)]
    public async Task OnlyWhoMayWriteRulesGetsTheButtons(Role role, bool isShown)
    {
        await SignInAsync(role);
        ShowOwnRules(CreateOwnRule());

        var page = Render<RulesPage>();

        page.WaitForAssertion(() => Assert.Contains("Name of component: linux-*", page.Markup, StringComparison.Ordinal));
        Assert.Contains("2 vulnerabilities would be set aside", page.Markup, StringComparison.Ordinal);
        Assert.Equal(isShown ? ["New rule", "Change", "Delete"] : [], page.FindAll("button").Select(x => x.TextContent).Where(x => x is "New rule" or "Change" or "Delete"));
    }

    [Theory]
    [InlineData(Role.Editor, false)]
    [InlineData(Role.Administrator, true)]
    public async Task ARuleThatCannotBeUsedCanOnlyBeDeleted(Role role, bool isShown)
    {
        await SignInAsync(role);
        ShowOwnRules(CreateOwnRule() with { Scope = null, Counts = null, IsOn = true });

        var page = Render<RulesPage>();

        page.WaitForAssertion(() => Assert.Contains("This version of Vardhall cannot use this rule, so it does nothing. It is on, so no other rule sets anything aside either.", page.Markup, StringComparison.Ordinal));
        Assert.Equal(isShown ? ["Delete"] : [], page.FindAll("button").Select(x => x.TextContent).Where(x => x is "Change" or "Delete"));
    }

    [Fact]
    public async Task ANumberThatNobodyKnowsIsNotZero()
    {
        await SignInAsync(Role.Editor);
        ShowOwnRules(CreateOwnRule() with { Counts = new RuleCounts(null, null, 0, []) });

        var page = Render<RulesPage>();

        page.WaitForAssertion(() => Assert.Contains("Nobody can say how many it matches now.", page.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("would be set aside", page.Markup, StringComparison.Ordinal);
    }

    /// <summary>Otherwise the next click would overwrite what somebody else did.</summary>
    [Fact]
    public async Task AFormAboutAnOldVersionIsClosed()
    {
        await SignInAsync(Role.Editor);
        var rule = CreateOwnRule();
        ShowOwnRules(rule);
        var page = Render<RulesPage>();
        page.WaitForAssertion(() => Assert.Contains(page.FindAll("button"), x => x.TextContent == "Change"));
        await page.FindAll("button").Single(x => x.TextContent == "Change").ClickAsync(new());
        Assert.Equal("Kernel headers", page.Find("form input").GetAttribute("value"));
        _host.Answers[$"rules/own/{rule.Id}"] = (HttpStatusCode.Conflict, """{"reason":"Somebody else changed this rule."}""");
        ShowOwnRules(rule with { Version = 8, Scope = rule.Scope! with { ComponentNames = ["linux-libc-*"] } });

        await page.Find("form").SubmitAsync();

        page.WaitForAssertion(() => Assert.Contains("Somebody else changed this rule.", page.Markup, StringComparison.Ordinal));
        Assert.Contains("linux-libc-*", page.Markup, StringComparison.Ordinal);
        Assert.Empty(page.FindAll("form"));
        Assert.Equal(7u, JsonSerializer.Deserialize(_host.Bodies.Single(), ApiJsonContext.Default.OwnRuleRequest)!.Version);
    }

    [Fact]
    public async Task ARuleIsDeletedOnlyAfterASecondClick()
    {
        await SignInAsync(Role.Editor);
        var rule = CreateOwnRule();
        ShowOwnRules(rule);
        _host.Answers[$"rules/own/{rule.Id}?version=7"] = (HttpStatusCode.OK, """{"step":"Done"}""");
        var page = Render<RulesPage>();
        page.WaitForAssertion(() => Assert.Contains(page.FindAll("button"), x => x.TextContent == "Delete"));

        await page.FindAll("button").Single(x => x.TextContent == "Delete").ClickAsync(new());
        Assert.DoesNotContain(_host.Paths, x => x.Contains("version=7", StringComparison.Ordinal));
        await page.FindAll("button").Single(x => x.TextContent == "Delete it for good").ClickAsync(new());

        page.WaitForAssertion(() => Assert.Contains("The rule is deleted.", page.Markup, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(Role.Administrator, CheckMode.Count, "Off|Only count|On", "")]
    [InlineData(Role.Administrator, CheckMode.On, "Off|Only count|On", "")]
    [InlineData(Role.Editor, CheckMode.Count, "Off|Only count", "Only an administrator can turn it on.")]
    [InlineData(Role.Editor, CheckMode.On, "", "Only an administrator can change a rule that is on.")]
    [InlineData(Role.Viewer, CheckMode.Count, "", "")]
    public async Task OnlyAnAdministratorSeesTheButtonThatTurnsARuleOn(Role role, CheckMode mode, string buttons, string note)
    {
        await SignInAsync(role);
        Answer<IReadOnlyList<RuleStatus>>("rules", []);
        Answer<IReadOnlyList<OwnRuleInfo>>("rules/own", [CreateOwnRule() with { Mode = mode, IsOn = mode == CheckMode.On }]);

        var page = Render<RulesPage>();

        page.WaitForAssertion(() => Assert.Contains("Kernel headers", page.Markup, StringComparison.Ordinal));
        Assert.Equal(buttons, string.Join('|', page.FindAll("[aria-label='What Kernel headers does'] button").Select(x => x.TextContent)));
        Assert.Equal(note.Length > 0, page.Markup.Contains("Only an administrator", StringComparison.Ordinal));
        Assert.Contains(note, page.Markup, StringComparison.Ordinal);
        Assert.Contains(mode == CheckMode.On ? "Sets aside" : "Would set aside", page.Markup, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARuleFromAFileIsChangedThere(bool isUsable)
    {
        await SignInAsync(Role.Administrator);
        Answer<IReadOnlyList<RuleStatus>>("rules", []);
        var rule = CreateOwnRule() with { File = "kernel.json" };
        Answer<IReadOnlyList<OwnRuleInfo>>("rules/own", [isUsable ? rule : rule with { Scope = null }]);

        var page = Render<RulesPage>();

        page.WaitForAssertion(() => Assert.Contains("It comes from the file kernel.json, which also says whether it is on.", page.Markup, StringComparison.Ordinal));
        Assert.Equal(!isUsable, page.Markup.Contains("or change its file", StringComparison.Ordinal));
        Assert.Empty(page.FindAll("[aria-label='What Kernel headers does'] button, button[aria-label='Change Kernel headers'], button[aria-label='Delete Kernel headers']"));
    }

    [Theory]
    [InlineData(2, 0, "2 rules were added, and only count.")]
    [InlineData(0, 1, "No rule was added. 1 was there already.")]
    [InlineData(1, 3, "1 rule was added, and only counts. 3 were there already.")]
    public async Task AFileWithRulesIsSentAsItIs(int added, int existing, string expected)
    {
        await SignInAsync(Role.Editor);
        Answer<IReadOnlyList<RuleStatus>>("rules", []);
        Answer<IReadOnlyList<OwnRuleInfo>>("rules/own", [CreateOwnRule()]);
        _host.Answers["rules/own/file"] = (HttpStatusCode.OK, JsonSerializer.Serialize(new RuleImport(added, existing), ApiJsonContext.Default.RuleImport));
        var page = Render<RulesPage>();
        page.WaitForAssertion(() => Assert.Single(page.FindAll("a[download]")));

        page.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("{ \"unknown\": 1 }", "rules.json"));

        page.WaitForAssertion(() => Assert.Contains(expected, page.Markup, StringComparison.Ordinal));
        Assert.Contains("{ \"unknown\": 1 }", _host.Bodies);
    }

    [Fact]
    public async Task AViewerSavesTheRulesAndAddsNone()
    {
        await SignInAsync(Role.Viewer);
        Answer<IReadOnlyList<RuleStatus>>("rules", []);
        Answer<IReadOnlyList<OwnRuleInfo>>("rules/own", [CreateOwnRule()]);

        var page = Render<RulesPage>();

        page.WaitForAssertion(() => Assert.Equal("api/rules/own/file", page.Find("a[download]").GetAttribute("href")));
        Assert.Empty(page.FindAll("input[type=file]"));
    }

    [Fact]
    public async Task TheButtonSendsTheModeAndTheVersion()
    {
        await SignInAsync(Role.Administrator);
        Answer<IReadOnlyList<RuleStatus>>("rules", []);
        var rule = CreateOwnRule();
        Answer<IReadOnlyList<OwnRuleInfo>>("rules/own", [rule]);
        _host.Answers[$"rules/own/{rule.Id}/mode"] = (HttpStatusCode.NoContent, "");
        var page = Render<RulesPage>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[aria-label='What Kernel headers does'] button")));

        await page.FindAll("[aria-label='What Kernel headers does'] button")[2].ClickAsync(new());

        page.WaitForAssertion(() => Assert.Contains("The rule is on.", page.Markup, StringComparison.Ordinal));
        Assert.Contains(_host.Bodies, x => x == """{"mode":"On","version":7}""");
    }

    [Theory]
    [InlineData(2, "other rules would set aside 2 vulnerabilities of these")]
    [InlineData(0, "other rules would set aside 0 vulnerabilities of these")]
    [InlineData(null, "Nobody can say now how many of these other rules would set aside")]
    public async Task ARuleSaysWhatOthersWouldSetAsideWithoutIt(int? number, string expected)
    {
        await SignInAsync(Role.Administrator);
        Answer<IReadOnlyList<RuleStatus>>("rules", []);
        Answer<IReadOnlyList<OwnRuleInfo>>("rules/own", [CreateOwnRule() with { Mode = CheckMode.On, IsOn = true, Protects = number, Scope = new() { Effect = RuleEffect.Urgent, ComponentNames = ["linux-*"], IsEverywhere = true } }]);

        var page = Render<RulesPage>();

        page.WaitForAssertion(() => Assert.Contains(expected, page.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public void AVulnerabilitySaysWhichRuleMakesItUrgent()
    {
        ShowFinding(CreateDetail() with { Summary = CreateFinding() with { IsUrgent = true, Rules = [new("Passwords", "They leak", RuleEffect.Urgent)] } });

        var page = Render<FindingPage>();

        page.WaitForAssertion(() => Assert.Contains("Marked as urgent by a rule", page.Markup, StringComparison.Ordinal));
        Assert.Contains("Urgent by a rule", page.Markup, StringComparison.Ordinal);
        Assert.Contains("They leak", page.Markup, StringComparison.Ordinal);
    }

    private static OwnRuleInfo CreateOwnRule() => new()
    {
        Mode = CheckMode.Count,
        Id = Guid.Parse("0197a000-0000-7000-8000-000000000001"),
        Version = 7,
        Name = "Kernel headers",
        Reason = "No kernel runs in a container",
        Scope = new() { Effect = RuleEffect.SetAside, HighestSeverity = Severity.Medium, ComponentNames = ["linux-*"], IsEverywhere = true },
        Counts = new RuleCounts(2, 1, 0, []),
        ChangedBy = "ada",
        ChangedAt = _readAt,
    };

    private static Product CreateProduct(string name) => new() { Name = name, Environments = 1, VersionsInUse = 1, FindingsInUse = 0, FindingsInNewest = 0 };

    private void ShowOwnRules(params OwnRuleInfo[] rules)
    {
        Answer<IReadOnlyList<RuleStatus>>("rules", []);
        Answer<IReadOnlyList<OwnRuleInfo>>("rules/own", rules);
    }

    [Fact]
    public async Task AnAdministratorTurnsTheRuleOn()
    {
        await SignInAsync(Role.Administrator);
        Answer<IReadOnlyList<RuleStatus>>("rules", [new(RuleKind.LowRisk, CheckMode.Off, null, null, null, null)]);
        _host.Answers["rules/LowRisk"] = (HttpStatusCode.OK, """{"step":"Done"}""");
        var page = Render<RulesPage>();
        page.WaitForAssertion(() => Assert.Equal(["Off", "Only count", "On"], page.FindAll("[aria-label='What the rule does'] button").Select(x => x.TextContent)));

        await page.FindAll("[aria-label='What the rule does'] button")[2].ClickAsync(new());

        page.WaitForAssertion(() => Assert.Contains("The rule is on.", page.Markup, StringComparison.Ordinal));
        Assert.Contains("rules/LowRisk", _host.Paths);
    }

    [Theory]
    [InlineData(CheckMode.Off, "Only an administrator can turn it on.", "Off", "Only count")]
    [InlineData(CheckMode.Count, "Only an administrator can turn it on.", "Off", "Only count")]
    [InlineData(CheckMode.On, "Only an administrator can change a rule that is on.")]
    public async Task AnEditorGetsNoButtonThatFails(CheckMode mode, string expected, params string[] buttons)
    {
        await SignInAsync(Role.Editor);
        Answer<IReadOnlyList<RuleStatus>>("rules", [new(RuleKind.LowRisk, mode, null, null, "ada", _readAt) { MissingValues = 2 }]);

        var page = Render<RulesPage>();

        page.WaitForAssertion(() => Assert.Contains(expected, page.Markup, StringComparison.Ordinal));
        Assert.Equal(buttons, page.FindAll("[aria-label='What the rule does'] button").Select(x => x.TextContent));
        // Without a number of matches, the reason is the source and not the values
        Assert.DoesNotContain("Dependency-Track needs the EPSS scores", page.Markup, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "It comes back by itself when one of the values changes.")]
    [InlineData(false, "The rule only counts now, so this stays open.")]
    public void ThePageOfAVulnerabilityNamesTheRule(bool isSetAside, string expected)
    {
        var build = new BuildLink { Id = Guid.NewGuid(), Kind = BuildKind.Container, Name = "shop", Version = "1", IsActive = true };
        Services.GetRequiredService<NavigationManager>().NavigateTo("vulnerability?vulnerability=CVE-2026-1&component=quill");
        Answer("vulnerability?vulnerability=CVE-2026-1&component=quill", CreateDetail() with { Summary = CreateFinding() with { Rules = [new("Low risk", "Its values", RuleEffect.SetAside, OnlyCounts: !isSetAside)] }, Builds = [new FindingBuild(build, false, IsSetAside: isSetAside)] });

        var page = Render<FindingPage>();

        page.WaitForAssertion(() => Assert.Contains(expected, page.Markup, StringComparison.Ordinal));
        Assert.Contains("Low risk", page.Markup, StringComparison.Ordinal);
        Assert.Contains("Its values", page.Markup, StringComparison.Ordinal);
        Assert.Equal(isSetAside, page.Markup.Contains("This does not mean that nothing is affected.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheListNamesWhatTheRulesSetAside(bool isOnlyCounting)
    {
        Answer("vulnerabilities?use=InUse&take=50", new FindingList { Counts = Enum.GetValues<FindingUse>().ToDictionary(x => x, _ => 0), Items = [], Total = 0, SetAside = 4, WouldSetAside = isOnlyCounting ? 3 : null });

        var page = Render<FindingsPage>();

        page.WaitForAssertion(() => Assert.Contains("Set aside by a rule", page.Markup, StringComparison.Ordinal));
        Assert.Equal(isOnlyCounting, page.Markup.Contains("The rule for low risk would set aside", StringComparison.Ordinal));
        Assert.Equal("4 set aside by a rule", Assert.Single(page.FindAll(".count a")).TextContent);
    }

    [Fact]
    public async Task AnExceptionWithoutAPageCanBeEnded()
    {
        await SignInAsync(Role.Editor);
        var exception = CreateException() with { Name = "Ink 3", IsNeeded = false };
        Answer<IReadOnlyList<ExceptionInfo>>("exceptions", [exception, CreateException() with { State = ExceptionState.Withdrawn }]);
        _host.Answers[$"exceptions/{exception.Id}"] = (HttpStatusCode.OK, """{"step":"Done"}""");
        var page = Render<ExceptionsPage>();
        page.WaitForAssertion(() => Assert.Single(page.FindAll("tbody button")));

        await page.Find("tbody button").ClickAsync(new());

        page.WaitForAssertion(() => Assert.Contains("The exception for Ink 3 does not count any more.", page.Markup, StringComparison.Ordinal));
        Assert.Contains($"exceptions/{exception.Id}", _host.Paths);
    }

    [Fact]
    public void WhatIsToleratedIsNotSaidToBeSupported()
    {
        Answer("support?use=InUse&toFix=true&take=50", new SupportList { Counts = Enum.GetValues<SupportState>().ToDictionary(x => x, x => x == SupportState.Ended ? 1 : 0), Items = [], Total = 0, Tolerated = 1, NotCovered = 0, FromDistribution = 0 });

        var page = Render<SupportPage>();

        page.WaitForAssertion(() => Assert.StartsWith("Nothing is open here. 1 release line that has ended or ends soon is tolerated.", page.Find(".empty").TextContent.Trim(), StringComparison.Ordinal));
        Assert.DoesNotContain("Nothing here is known", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void ALineWithoutALastDayNamesItsSourceAndTheFiles()
    {
        Answer("support-line?product=quill&line=1%2B", new SupportDetail
        {
            Summary = CreateSupport() with { LastDay = null, Source = "Invented dates" },
            IsOwn = false,
            Components = [],
            Containers = [],
            Applications = [_orders],
            Bundles = [],
            Usage = [],
            NewestBuilds = [],
            Files = [new ContainingFile("/usr/bin/scribe", [_orders])],
        });
        Go("support-line?product=quill&line=1%2B");

        var page = Render<SupportLinePage>();

        page.WaitForAssertion(() => Assert.Contains("Discontinued, according to Invented dates. No last day is published.", page.Markup, StringComparison.Ordinal));
        Assert.Contains("names no page about it", page.Markup, StringComparison.Ordinal);

        page.Render(x => x.Add(p => p.TabId, "files"));
        Assert.Contains("/usr/bin/scribe", page.FindAll("code").Select(x => x.TextContent));
    }

    [Fact]
    public void AReaderIsToldThatAPluginHasAReason()
    {
        Answer<IReadOnlyList<PluginStatus>>("plugins", [new PluginStatus { Name = "Invented", Contents = [], State = PluginState.Working, IsReasonHidden = true }]);

        var page = Render<PluginsPage>();

        page.WaitForAssertion(() => Assert.Contains("Administrators see what", page.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("Nothing is missing", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void ALineShowsItsDates()
    {
        Answer("support-line?product=quill&line=1%2B", new SupportDetail
        {
            Summary = CreateSupport() with { PolicyLink = "https://quill.example.com/support", SourceLink = "https://dates.example.com/quill" },
            LatestVersion = "1.9",
            NotesLink = "https://quill.example.com/notes/1.9",
            Successor = new SupportSuccessor("Quill 2", new DateOnly(2030, 1, 31)),
            Active = new SupportPeriod(null, HasEnded: true),
            Extended = new SupportPeriod(null, HasEnded: false),
            IsOwn = true,
            Components = [new SupportComponent("Quill", "1.0", null)],
            Containers = [],
            Applications = [_orders],
            Bundles = [],
            Usage = [],
            NewestBuilds = [new NewestBuild { Name = "Orders", Kind = BuildKind.Application, Build = null, IsAffected = null }],
        });
        Go("support-line?product=quill&line=1%2B");

        var page = Render<SupportLinePage>();

        page.WaitForAssertion(() => Assert.Equal("Quill 1", page.Find("h1").TextContent));
        Assert.Equal(["Ended, the day is not known", "2025-12-31", "No end announced", "1.9", "Quill 2, until 2030-01-31"], page.FindAll(".facts dd").Select(x => x.TextContent.Trim()));
        Assert.Contains("From your own list.", page.Markup, StringComparison.Ordinal);
        Assert.Equal(["https://quill.example.com/support", "https://quill.example.com/notes/1.9", "https://dates.example.com/quill"], page.FindAll(".lines .outside").Select(x => x.GetAttribute("href")));
        Assert.DoesNotContain("the source of these dates", page.Markup, StringComparison.Ordinal);

        page.Render(x => x.Add(p => p.TabId, "newest"));
        Assert.Contains("No build is marked as the newest", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void TheCauseOfAProblemIsBelowIt()
    {
        _host.Answers["overview"] = (HttpStatusCode.OK, JsonSerializer.Serialize(
            new Answer<Overview> { ReadAt = _readAt, Problems = ["Something is missing."], Details = ["Dependency-Track cannot be reached."], Content = CreateOverview() },
            ApiJsonContext.Default.GetTypeInfo(typeof(Answer<Overview>))!));

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Contains("Something is missing.", page.Find("[role=alert]").TextContent, StringComparison.Ordinal));
        Assert.Contains("Dependency-Track cannot be reached.", page.Find("[role=alert] details").TextContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"reason":"There is no such entry.","details":["Dependency-Track cannot be reached."]}""", 1)]
    [InlineData("""{"reason":"There is no such entry."}""", 0)]
    public void APageWithoutDataShowsTheCauseOnlyWhenItGetsOne(string body, int expected)
    {
        _host.Answers["overview"] = (HttpStatusCode.NotFound, body);

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Contains("There is no such entry.", page.Find("[role=alert]").TextContent, StringComparison.Ordinal));
        Assert.Equal(expected, page.FindAll("[role=alert] details").Count);
    }

    [Fact]
    public async Task AMomentFollowsTheChoiceOfTheReader()
    {
        var time = Render<Moment>(x => x.Add(m => m.Value, _moment));
        var local = _moment.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        Assert.Equal((local, "2026-01-01 12:30:05 UTC+00:00"), (time.Find("time").TextContent, time.Find("time").GetAttribute("title")));

        await time.InvokeAsync(() => Services.GetRequiredService<DisplaySettings>().UseUtcAsync(true));

        Assert.Equal(("2026-01-01 12:30:05 UTC+00:00", local), (time.Find("time").TextContent, time.Find("time").GetAttribute("title")));
        Assert.Equal("2026-01-01T12:30:05Z", time.Find("time").GetAttribute("datetime"));
    }

    [Theory]
    [InlineData("utc", "dark", true, "dark")]
    [InlineData("local", "purple", false, "system")]
    [InlineData(null, null, false, "system")]
    public async Task TheBrowserKeepsTheChoices(string? time, string? theme, bool usesUtc, string expected)
    {
        JSInterop.Setup<string?>("vardhallDisplay.get", "time").SetResult(time);
        JSInterop.Setup<string?>("vardhallDisplay.get", "theme").SetResult(theme);
        var display = Services.GetRequiredService<DisplaySettings>();

        await display.LoadAsync();

        Assert.Equal((usesUtc, expected), (display.UsesUtc, display.Theme));
    }

    [Fact]
    public void TheTopOfThePagesChangesTimesAndTheme()
    {
        var layout = Render<MainLayout>();
        Assert.Equal("Time: Local", layout.Find("[popovertarget=times]").TextContent.Trim());

        layout.FindAll("#times button")[1].Click();
        layout.FindAll("#display button")[2].Click();

        Assert.Equal("Time: UTC", layout.Find("[popovertarget=times]").TextContent.Trim());
        Assert.Equal(["UTC", "Dark"], layout.FindAll("[aria-pressed=true]").Select(x => x.TextContent).Order(StringComparer.Ordinal).Reverse());
        Assert.Equal([["time", "utc"], ["theme", "dark"]], JSInterop.Invocations["vardhallDisplay.set"].Select(x => x.Arguments.Select(a => a!.ToString()!).ToArray()));
    }

    [Theory]
    [InlineData("From 2026-01-01 12:00 UTC, and 2026-01-02 13:30 UTC.", "From |2026-01-01T12:00|, and |2026-01-02T13:30|.")]
    [InlineData("From 2026-01-01.", "From 2026-01-01.")]
    [InlineData("From 2026-13-01 12:00 UTC.", "From 2026-13-01 12:00 UTC.")]
    public void TheTimesInATextAreFound(string text, string expected) =>
        Assert.Equal(expected, string.Join('|', Text.SplitTimes(text).Select(x => x.Time?.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture) ?? x.Text)));

    [Theory]
    [InlineData(-210, "-03:30")]
    [InlineData(0, "+00:00")]
    [InlineData(345, "+05:45")]
    public void AZoneSaysItsDifference(int minutes, string expected) =>
        Assert.Equal($"Invented, now UTC{expected}", Text.Zone(_readAt, TimeZoneInfo.CreateCustomTimeZone("Invented", TimeSpan.FromMinutes(minutes), null, null)));

    /// <summary>The host refuses a later day, so nobody should be able to choose one.</summary>
    [Theory]
    [InlineData(5, 4, 3, 3)]
    [InlineData(24, 18, 12, 6)]
    [InlineData(null, null, null, 6)]
    public async Task TheFormsOfferNoLaterDayThanTheLimits(int? risk, int? review, int? key, int offeredForAKey)
    {
        // Without values the limits are not known. Then no form can name one, and the host still checks the day
        if (risk == null)
        {
            Answer("limits", new LimitList("", []));
            await Services.GetRequiredService<LimitTexts>().ReloadAsync();
        }
        else
        {
            UseLimits((LimitNames.AcceptedRisk, risk.Value), (LimitNames.ExceptionReview, review!.Value), (LimitNames.Key, key!.Value));
        }

        await SignInAsync(Role.Administrator);
        var today = DateOnly.FromDateTime(Services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime);

        ShowFinding(CreateDetail());
        var decision = Render<FindingPage>(x => x.Add(p => p.TabId, "decisions"));
        decision.WaitForAssertion(() => Assert.Single(decision.FindAll("form")));
        await decision.Find("form select").ChangeAsync(new ChangeEventArgs { Value = nameof(DecisionKind.RiskAccepted) });
        Assert.Equal(Write(risk), decision.Find("form input[type=date]").GetAttribute("max"));
        AssertSays(risk, decision.Find("#decision-end").TextContent);
        await decision.Find("form select").ChangeAsync(new ChangeEventArgs { Value = nameof(DecisionKind.NotAffected) });
        Assert.Null(decision.Find("form input[type=date]").GetAttribute("max"));

        Answer("support-line?product=quill&line=1%2B", CreateLine() with { Usage = [CreateUsage("east"), CreateUsage("west")], ToleratedIn = ["east"], Exceptions = [CreateException()] });
        Go("support-line?product=quill&line=1%2B");
        var line = Render<SupportLinePage>(x => x.Add(p => p.TabId, "exceptions"));
        line.WaitForAssertion(() => Assert.Contains(line.FindAll("button"), x => x.TextContent == "Review"));
        await line.FindAll("button").Single(x => x.TextContent == "Review").ClickAsync(new());
        Assert.Equal([Write(review), null, Write(review)], line.FindAll("form input[type=date]").Select(x => x.GetAttribute("max")));
        Assert.All(line.FindAll("form"), x => AssertSays(review, x.TextContent));

        _host.Answers["keys"] = (HttpStatusCode.OK, "[]");
        var keys = Render<KeysPage>();
        Assert.Equal((Write(offeredForAKey), Write(key)), (keys.Find("input[type=date]").GetAttribute("value"), keys.Find("input[type=date]").GetAttribute("max")));
        AssertSays(key, keys.Find("#key-end").TextContent);

        string? Write(int? months) => months is { } value ? today.AddMonths(value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;

        static void AssertSays(int? months, string text)
        {
            if (months == null)
            {
                Assert.DoesNotContain("At most", text, StringComparison.Ordinal);
            }
            else
            {
                Assert.Contains($"At most {(months == 12 ? "a year" : $"{months} months")} from now.", text, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task ADecisionCanLastAsLongAsTheCalendar()
    {
        await SignInAsync(Role.Editor);
        ShowFinding(CreateDetail());
        var page = Render<FindingPage>(x => x.Add(p => p.TabId, "decisions"));
        page.WaitForAssertion(() => Assert.Single(page.FindAll("form")));
        Assert.DoesNotContain("The day is over", page.Markup, StringComparison.Ordinal);

        await page.Find("form input[type=date]").ChangeAsync(new ChangeEventArgs { Value = "2026-06-30" });
        Assert.Equal("2026-07-01T00:00:00Z", page.Find("#decision-end time").GetAttribute("datetime"));

        await page.Find("form input[type=date]").ChangeAsync(new ChangeEventArgs { Value = "9999-12-31" });
        Assert.DoesNotContain("The day is over", page.Markup, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("2026-12-27", "Today")]
    [InlineData("2026-12-28", "In 1 day")]
    [InlineData("2027-02-10", "In 45 days")]
    [InlineData("2024-11-12", "2 years ago")]
    [InlineData("2026-12-26", "1 day ago")]
    [InlineData("2027-06-27", "In 6 months")]
    public void ADayIsComparedAsADay(string day, string expected) =>
        Assert.Equal(expected, Text.Distance(DateOnly.Parse(day, CultureInfo.InvariantCulture), new DateOnly(2026, 12, 27)));

    private static IEnumerable<string> GetTabs(IRenderedComponent<IComponent> page) => page.FindAll(".tabs a").Select(x => Normalize(x.TextContent));

    private static IEnumerable<string> GetChosen(IRenderedComponent<IComponent> page) => page.FindAll(".severities [aria-pressed=true]").Select(x => Normalize(x.TextContent));

    private static string GetTab(IRenderedComponent<IComponent> page) => Normalize(page.Find(".tabs [aria-current]").TextContent);

    private static string Normalize(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static SupportSummary CreateSupport() => new()
    {
        Product = "quill",
        Line = "1+",
        Name = "Quill 1",
        Versions = ["1.0", "1.5"],
        State = SupportState.Ended,
        LastDay = new DateOnly(2025, 12, 31),
        ExtendedLastDay = new DateOnly(2028, 12, 31),
        Environments = 1,
        Products = [new ProductLink("Orders", _orders.Id!.Value, "4.2.96")],
        Use = FindingUse.InUse,
        Newest = NewestState.Free,
    };

    private Task SignInAsync(Role role) => SignInAsync([.. Access.GetPermissions(role)]);

    private async Task SignInAsync(params string[] permissions)
    {
        _host.Answers["session"] = (HttpStatusCode.OK, JsonSerializer.Serialize(new SessionInfo("ada", null, true) { Permissions = permissions }, ApiJsonContext.Default.SessionInfo));
        await Services.GetRequiredService<SessionState>().LoadAsync();
    }

    private void ShowFinding(FindingDetail detail)
    {
        const string Address = "vulnerability?vulnerability=CVE-2026-1&component=x";
        Answer(Address, detail);
        Go(Address);
    }

    private static DecisionInfo CreateDecision() => new() { Id = Guid.NewGuid(), Kind = DecisionKind.NotAffected, Scope = DecisionScope.Everywhere, State = DecisionState.Active, Reason = "Never called", MadeBy = "ada", MadeAt = _readAt };

    private void Go(string address) => Services.GetRequiredService<NavigationManager>().NavigateTo(address);

    [Fact]
    public void ThePageSaysThatItWaits()
    {
        Answer("overview", CreateOverview());
        _host.Gate = new TaskCompletionSource();

        var page = Render<OverviewPage>();

        Assert.StartsWith("Reading the data.", page.Find("[role=status]").TextContent.Trim(), StringComparison.Ordinal);
        Assert.NotNull(page.Find(".spinner[aria-hidden=true]"));
        _host.Gate.SetResult();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".waiting")));
    }

    [Fact]
    public void AnotherFilterKeepsTheOldListUntilTheNewOneIsThere()
    {
        var none = new SupportList { Counts = Enum.GetValues<SupportState>().ToDictionary(x => x, _ => 0), Items = [], Total = 0, NotCovered = 0, FromDistribution = 0 };
        Answer("support?use=InUse&state=Supported&take=50", none);
        Answer("support?use=InUse&toFix=true&take=50", none with { Items = [CreateSupport()], Total = 1 });
        Go("support?state=Supported");
        var page = Render<SupportPage>();
        page.WaitForAssertion(() => Assert.StartsWith("Nothing with published support dates", page.Find(".empty").TextContent, StringComparison.Ordinal));
        Assert.Equal("false", page.Find(".kept-content").GetAttribute("aria-busy"));

        _host.Gate = new TaskCompletionSource();
        Go("support?state=ToFix");

        page.WaitForAssertion(() => Assert.Equal("true", page.Find(".kept-content").GetAttribute("aria-busy")));
        Assert.Equal(["In use", "To fix"], page.FindAll("[aria-pressed=true]").Select(x => x.TextContent));
        // The empty list is the one of the old filter, so it must not say that nothing has ended
        Assert.StartsWith("Nothing with published support dates", page.Find(".empty").TextContent, StringComparison.Ordinal);
        Assert.NotNull(page.Find(".kept .spinner"));
        Assert.Empty(page.FindAll("[aria-busy] [role=status].waiting"));

        _host.Gate.SetResult();
        page.WaitForAssertion(() => Assert.Single(page.FindAll("tbody tr")));
        Assert.Empty(page.FindAll(".waiting"));
    }

    [Fact]
    public void TheLastOfSeveralFiltersCounts()
    {
        var list = new SupportList { Counts = Enum.GetValues<SupportState>().ToDictionary(x => x, _ => 1), Items = [CreateSupport() with { Name = "First" }], Total = 1, NotCovered = 0, FromDistribution = 0 };
        Answer("support?use=InUse&toFix=true&take=50", list);
        Answer("support?use=InUse&state=Ended&take=50", list with { Items = [CreateSupport() with { Name = "Second" }] });
        Answer("support?use=InUse&state=Supported&take=50", list with { Items = [CreateSupport() with { Name = "Third" }] });
        var page = Render<SupportPage>();
        page.WaitForAssertion(() => Assert.Equal("First", page.Find("tbody .name a").TextContent));

        _host.Gate = new TaskCompletionSource();
        Go("support?state=Ended");
        Go("support?state=Supported");
        page.WaitForAssertion(() => Assert.Equal(3, _host.Paths.Count));
        Assert.Equal("First", page.Find("tbody .name a").TextContent);
        _host.Gate.SetResult();

        page.WaitForAssertion(() => Assert.Equal("Third", page.Find("tbody .name a").TextContent));
        Assert.Equal("false", page.Find(".kept-content").GetAttribute("aria-busy"));
        Assert.Empty(page.FindAll(".waiting"));
    }

    [Fact]
    public async Task ASecondClickOnShowMoreAsksForNothingMore()
    {
        var list = new SupportList { Counts = Enum.GetValues<SupportState>().ToDictionary(x => x, _ => 1), Items = [.. Enumerable.Repeat(CreateSupport(), 50)], Total = 400, NotCovered = 0, FromDistribution = 0 };
        Answer("support?use=InUse&toFix=true&take=50", list);
        Answer("support?use=InUse&toFix=true&take=100", list with { Items = [.. Enumerable.Repeat(CreateSupport(), 100)] });
        var page = Render<SupportPage>();
        page.WaitForAssertion(() => Assert.Equal(50, page.FindAll("tbody tr").Count));

        _host.Gate = new TaskCompletionSource();
        page.Find(".more button").Click();
        page.WaitForAssertion(() => Assert.Equal(2, _host.Paths.Count));
        // On a busy computer, one that nobody waits for could come after the answer, where it rightly asks for more
        await page.Find(".more button").ClickAsync().WaitAsync(TimeSpan.FromSeconds(30), Xunit.TestContext.Current.CancellationToken);
        _host.Gate.SetResult();

        page.WaitForAssertion(() => Assert.Equal(100, page.FindAll("tbody tr").Count));
        Assert.Equal(["support?use=InUse&toFix=true&take=50", "support?use=InUse&toFix=true&take=100"], _host.Paths);
    }

    [Fact]
    public void TheListLinksToWhatAnExceptionCovers()
    {
        var cover = new ExceptionCover("quill", "1", "Quill 1", ExceptionCause.NoReplacement, new DateOnly(2026, 7, 1));
        var list = new FindingList { Counts = CreateCounts(), Items = [CreateFinding()], Total = 1, Decided = 1, FalseAlarms = 2, Covered = 3 };
        Answer("vulnerabilities?use=InUse&take=50", list);
        Answer("vulnerabilities?use=InUse&covered=true&take=50", list with { Items = [CreateFinding() with { Exceptions = [cover] }] });
        var page = Render<FindingsPage>();
        page.WaitForAssertion(() => Assert.Contains("Not in these numbers: 1 with a decision, 2 false alarms and 3 covered by an exception", Normalize(page.Find(".summary").TextContent), StringComparison.Ordinal));

        Go(page.FindAll(".summary a")[2].GetAttribute("href")!);

        page.WaitForAssertion(() => Assert.Contains("Covered until 2026-07-01 by the exception for Quill 1. There is no replacement", Normalize(page.Find("tbody").TextContent), StringComparison.Ordinal));
        Assert.Equal("support-line/exceptions?product=quill&line=1", page.Find("tbody small a").GetAttribute("href"));
    }

    [Fact]
    public void AFailureReplacesTheOldList()
    {
        Answer("support?use=InUse&toFix=true&take=50", new SupportList { Counts = Enum.GetValues<SupportState>().ToDictionary(x => x, _ => 1), Items = [CreateSupport()], Total = 1, NotCovered = 0, FromDistribution = 0 });
        var page = Render<SupportPage>();
        page.WaitForAssertion(() => Assert.Single(page.FindAll("tbody tr")));

        Go("support?state=Ended");

        page.WaitForAssertion(() => Assert.Equal("This page has no data", page.Find("[role=alert] h2").TextContent));
        Assert.Empty(page.FindAll("tbody tr"));
        Assert.Empty(page.FindAll(".waiting"));
    }

    [Fact]
    public void AnotherBuildNeverShowsTheOneBefore()
    {
        var other = _orders with { Id = Guid.NewGuid(), Name = "Billing" };
        foreach (var build in new[] { _orders, other })
        {
            Answer($"builds/{build.Id}", new BuildDetail { Build = build, IsLatest = false, Lines = [], IsClosed = false, Environments = [], Contents = [], Bundles = [], Related = [], Components = [] });
        }

        var page = Render<BuildPage>(x => x.Add(p => p.Id, _orders.Id!.Value));
        page.WaitForAssertion(() => Assert.StartsWith("Orders", page.Find("h1").TextContent, StringComparison.Ordinal));

        _host.Gate = new TaskCompletionSource();
        page.Render(x => x.Add(p => p.Id, other.Id!.Value));

        Assert.NotNull(page.Find(".waiting"));
        Assert.DoesNotContain("Orders", page.Markup, StringComparison.Ordinal);
        _host.Gate.SetResult();
        page.WaitForAssertion(() => Assert.StartsWith("Billing", page.Find("h1").TextContent, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, null, "")]
    [InlineData(null, "https://endoflife.example/quill", "endoflife.example")]
    [InlineData("https://quill.example/support", "https://endoflife.example/quill", "Support policy")]
    public void AnUnknownMakerIsEmpty(string? policy, string? source, string expected) =>
        Assert.Equal(expected, string.Join("", Render<MakerLink>(x => x.Add(p => p.Policy, policy).Add(p => p.Source, source)).FindAll("a").Select(x => x.FirstChild!.TextContent.Trim())));

    [Theory]
    [InlineData(1, "In p0")]
    [InlineData(3, "In p0, p1, p2")]
    [InlineData(5, "In p0, p1, p2 and 2 more")]
    public void EachProductOpensItsBuild(int count, string expected)
    {
        List<ProductLink> items = [.. Enumerable.Range(0, count).Select(x => new ProductLink($"p{x}", Guid.NewGuid(), "1.0"))];

        var text = Render<InProducts>(x => x.Add(p => p.Items, items));

        Assert.Equal(expected, Normalize(string.Concat(text.Nodes.Select(x => x.TextContent))));
        Assert.Equal(items.Take(3).Select(x => ($"build/{x.Build}", $"{x.Name} 1.0")), text.FindAll("a").Select(x => (x.GetAttribute("href")!, x.GetAttribute("title")!)));
    }

    private void Answer<T>(string address, T content, params string[] problems) =>
        _host.Answers[address] = (HttpStatusCode.OK, JsonSerializer.Serialize(new Answer<T> { ReadAt = _readAt, Problems = problems, Content = content }, ApiJsonContext.Default.GetTypeInfo(typeof(Answer<T>))!));

    private void UseLimits(params (string Name, decimal Value)[] changed)
    {
        Answer("limits", CreateLimits("", changed));
        _ = Services.GetRequiredService<LimitTexts>().ReloadAsync();
    }

    private static LimitList CreateLimits(string version, params (string Name, decimal Value)[] changed) =>
        new(version, [.. InstanceLimits.Default.All.Select(x => changed.FirstOrDefault(c => c.Name == x.Name) is { Name: not null } other ? x with { Value = other.Value, ChangedBy = "ada", ChangedAt = _readAt } : x)]);

    private static Overview CreateOverview() => new()
    {
        FindingsInUse = 0,
        Top = [],
        Environments = 2,
        BuildsInUse = 3,
        ActiveBuilds = 4,
        ObsoleteBuilds = 5,
        ImportedInLastDay = 1,
        EmptyEntries = [],
        MissingTotal = 0,
        Missing = [],
        NotCheckedComponents = 0,
        NotIdentifiedComponents = 0,
    };

    private static FindingSummary CreateFinding() => new()
    {
        Vulnerability = "CVE-2026-1",
        Component = "pkg:nuget/Newtonsoft.Json@12.0.1",
        ComponentName = "Newtonsoft.Json",
        ComponentVersion = "12.0.1",
        Rating = new Rating(Severity.High, 7.5),
        Environments = 2,
        Products = [new ProductLink("Orders", _orders.Id!.Value, "4.2.96")],
        Use = FindingUse.InUse,
        Newest = NewestState.Free,
    };

    private static SupportDetail CreateLine() => new() { Summary = CreateSupport(), IsOwn = false, Components = [], Containers = [], Applications = [], Bundles = [], Usage = [], NewestBuilds = [] };

    private static UsageRow CreateUsage(string environment) => new() { Environment = environment, Applications = [], Containers = [] };

    private static ExceptionInfo CreateException() => new()
    {
        Id = Guid.NewGuid(),
        Product = "quill",
        Line = "1+",
        Name = "Quill 1",
        Environments = ["east"],
        IsEverywhere = false,
        Cause = ExceptionCause.Obligation,
        Responsible = "Ada",
        Measures = "Not reachable from outside",
        RequiredUntil = new DateOnly(2028, 1, 31),
        ReviewOn = new DateOnly(2026, 6, 30),
        State = ExceptionState.Active,
        MadeBy = "grace",
        MadeAt = _readAt,
    };

    private static FindingDetail CreateDetail() => new() { Summary = CreateFinding(), OtherNames = [], Containers = [], Applications = [], Bundles = [], Usage = [], Sources = [], NewestBuilds = [] };

    private static Dictionary<FindingUse, int> CreateCounts() => Enum.GetValues<FindingUse>().ToDictionary(x => x, _ => 1);

    private sealed class AnswerHandler : HttpMessageHandler
    {
        /// <summary>By what follows "/api/", with or without the method in front of it.</summary>
        public Dictionary<string, (HttpStatusCode Status, string Body)> Answers { get; } = [];

        public List<string> Paths { get; } = [];

        /// <summary>The answers wait for it.</summary>
        public TaskCompletionSource? Gate { get; set; }

        /// <summary>Only the answers for paths that start with it wait.</summary>
        public string GatedPath { get; set; } = "";

        /// <summary>Of the last request that had to wait.</summary>
        public CancellationToken LastToken { get; private set; }

        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.PathAndQuery["/api/".Length..];
            Paths.Add(path);
            if (request.Content != null)
            {
                Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
            }

            if ((Gate != null) && path.StartsWith(GatedPath, StringComparison.Ordinal))
            {
                LastToken = cancellationToken;
                await Gate.Task.WaitAsync(cancellationToken);
            }

            var (status, body) = Answers.TryGetValue($"{request.Method} {path}", out var answer) || Answers.TryGetValue(path, out answer) ? answer : (HttpStatusCode.NotFound, $$"""{"reason":"No answer for {{path}}"}""");
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, body.StartsWith('<') ? "text/html" : "application/json") };
        }
    }
}
