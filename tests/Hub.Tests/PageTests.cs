using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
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

    private readonly AnswerHandler _host = new();

    public PageTests()
    {
        // The browser keeps the choices of the reader
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton<DisplaySettings>();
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
        Answer("overview", CreateOverview() with { FindingsInUse = 1, Top = [CreateFinding()] });

        var page = Render<OverviewPage>();

        page.WaitForAssertion(() => Assert.Equal("1 vulnerability in use", page.Find("h1").TextContent));
        Assert.Equal("Newtonsoft.Json 12.0.1", page.Find(".findings a").TextContent);
        Assert.Equal("High 7.5", page.Find(".findings .badge").TextContent);
        Assert.Contains("Not found in the newest build", page.Find(".findings").TextContent, StringComparison.Ordinal);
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

        var page = Render<FindingPage>();

        page.WaitForAssertion(() => Assert.Contains("Never called", page.Markup, StringComparison.Ordinal));
        Assert.Equal(isShown, page.FindAll("form").Count == 1);
        Assert.Equal(isShown, page.FindAll("button").Any(x => x.TextContent == "Undo"));
    }

    [Fact]
    public async Task ADecisionIsSentAndTheFindingIsReadAgain()
    {
        await SignInAsync(Role.Editor);
        ShowFinding(CreateDetail() with { Builds = [new FindingBuild(_orders, false)] });
        var page = Render<FindingPage>();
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

        page.WaitForAssertion(() => Assert.Equal("No build is marked as in use", page.Find("h1").TextContent));
        Assert.Contains("vardhall mark", page.Markup, StringComparison.Ordinal);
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

        page.WaitForAssertion(() => Assert.Equal($"{Name} 12.0.1", page.Find("h1").TextContent));
        Assert.Empty(page.FindAll("img"));
        Assert.Equal(Name, page.Find(".description").TextContent);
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
        Go("components");

        var page = Render<ComponentsPage>();
        page.Find("input").Input("ab");
        page.Find("form").Submit();

        Assert.Empty(_host.Paths);
        Assert.Contains("at least 3", page.Find("[role=alert]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void ASearchGoesToItsOwnAddress()
    {
        Answer("search?q=a%26b%20c", new SearchResult { Query = "a&b c", Components = [], Builds = [] });
        Go("components");
        var page = Render<ComponentsPage>();

        page.Find("input").Input(" a&b c ");
        page.Find("form").Submit();

        Assert.EndsWith("components?q=a%26b%20c", Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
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
        Go("components?q=quill");
        var page = Render<ComponentsPage>();
        page.WaitForAssertion(() => Assert.Contains("1 environment", page.Find(".summary").TextContent, StringComparison.Ordinal));

        page.FindAll(".segments button")[1].Click();

        Assert.Equal("true", page.FindAll(".segments button")[1].GetAttribute("aria-pressed"));
        Assert.Contains("The vulnerabilities are not known", page.Find(".summary").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnknownVulnerabilityIsNotCalledSafe()
    {
        Answer("search?q=CVE-2026-404", new SearchResult { Query = "CVE-2026-404", Components = [], Builds = [], Vulnerability = new VulnerabilityHit { IsKnown = false, Names = [], Usage = [], Unused = [], ObsoleteBuilds = 0 } });
        Go("components?q=CVE-2026-404");

        var page = Render<ComponentsPage>();

        page.WaitForAssertion(() => Assert.Contains("does not mean that nothing is affected", page.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public void TheFiltersOfTheFindingsAreInTheAddress()
    {
        Answer("vulnerabilities?use=InUse&severe=false&environment=a%2Fb&take=50", new FindingList { Counts = CreateCounts(), Items = [CreateFinding()], Total = 1 });
        Answer("vulnerabilities?use=Newest&severe=false&environment=a%2Fb&take=50", new FindingList { Counts = CreateCounts(), Items = [], Total = 0 });
        Go("vulnerabilities?environment=a%2Fb");
        var page = Render<FindingsPage>();
        page.WaitForAssertion(() => Assert.Single(page.FindAll("tbody tr")));

        page.FindAll(".segments button")[1].Click();

        Assert.EndsWith("vulnerabilities?use=Newest&severe=false&environment=a%2Fb", Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
        page.WaitForAssertion(() => Assert.Contains("nothing that matches", page.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public void MoreFindingsAreAskedForWhenTheListIsCut()
    {
        Answer("vulnerabilities?use=InUse&severe=false&take=50", new FindingList { Counts = CreateCounts(), Items = [CreateFinding()], Total = 2 });
        Answer("vulnerabilities?use=InUse&severe=false&take=100", new FindingList { Counts = CreateCounts(), Items = [CreateFinding(), CreateFinding() with { Vulnerability = "CVE-2026-2" }], Total = 2 });
        Go("vulnerabilities");
        var page = Render<FindingsPage>();
        page.WaitForAssertion(() => Assert.Contains("Showing 1 of 2", page.Find(".more").TextContent, StringComparison.Ordinal));

        page.Find(".more button").Click();

        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll("tbody tr").Count));
        Assert.Empty(page.FindAll(".more"));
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
        Assert.Equal("Not identified", page.Find("tbody .badge").TextContent);
        Assert.Equal(["Line 4.2", "Line closed"], page.FindAll(".head .badge").Select(x => x.TextContent));
    }

    [Theory]
    [InlineData("", "Overview")]
    [InlineData("vulnerability?vulnerability=a", "Vulnerabilities")]
    [InlineData("build/018f3f5e-5d0a-7c44-9f3b-5a7c1f0e2d11", "Products")]
    [InlineData("environment?name=a", "Environments")]
    [InlineData("support-line?product=a&line=1", "End of life")]
    public void TheMenuShowsWhereTheReaderIs(string address, string expected)
    {
        Go(address);

        var layout = Render<MainLayout>();

        Assert.Equal(expected, Assert.Single(layout.FindAll("[aria-current=page]")).TextContent);
        Assert.Equal(["Overview", "Vulnerabilities", "End of life", "Components", "Products", "Environments", "Plugins"], layout.FindAll("#menu a").Select(x => x.TextContent));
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
        var entry = new ApiEntry { Name = "policy/v1beta1 PodDisruptionBudget", Kind = "PodDisruptionBudget", State = ApiState.Gone, RemovedIn = "1.25", Replacement = "policy/v1", ReplacementSince = "1.21" };
        var list = new ApiList
        {
            Counts = new Dictionary<ApiState, int> { [ApiState.Gone] = 1, [ApiState.Leaving] = 0, [ApiState.Deprecated] = 0 },
            Items = [new ApiSummary { Entry = entry, Environments = 0, Products = ["shop-chart"], Use = FindingUse.Newest, Newest = NewestState.Affected }],
            NotListed = 2,
            LowestRelease = "1.33",
        };
        Answer("kubernetes-apis", list);
        Answer("kubernetes-apis?use=InUse", list with { Counts = new Dictionary<ApiState, int> { [ApiState.Gone] = 0, [ApiState.Leaving] = 0, [ApiState.Deprecated] = 0 }, Items = [], LowestRelease = null });

        var page = Render<ApisPage>();

        page.WaitForAssertion(() => Assert.StartsWith("Gone in Kubernetes 1.33: 1.", page.Find(".summary").TextContent.Trim(), StringComparison.Ordinal));
        Assert.Equal("Gone since 1.25", page.Find("tbody .badge").TextContent);
        Assert.Contains("policy/v1, since 1.21", page.Find("tbody").TextContent, StringComparison.Ordinal);

        Go("kubernetes-apis?use=InUse");
        page.WaitForAssertion(() => Assert.Contains("--kubernetes-version", page.Find(".note").TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain("Gone", page.Find(".summary").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSupportPageShowsBothDatesAndWhatHasNone()
    {
        Answer("support?use=InUse&toFix=true&take=50", new SupportList
        {
            Counts = new Dictionary<SupportState, int> { [SupportState.Ended] = 1, [SupportState.EndsSoon] = 0, [SupportState.NotKnown] = 1, [SupportState.Supported] = 0 },
            Items = [CreateSupport(), CreateSupport() with { Line = null, Name = "Quill", Versions = [""], State = SupportState.NotKnown, LastDay = null, ExtendedLastDay = null }],
            Total = 2,
            NotCovered = 1200,
            FromDistribution = 1,
            DatesFrom = _readAt,
        });

        var page = Render<SupportPage>();

        page.WaitForAssertion(() => Assert.Equal(["Ended 2025-12-31", "Not known"], page.FindAll("tbody .badge").Select(x => x.TextContent)));
        Assert.Equal(["support-line?product=quill&line=1%2B", "support-line?product=quill&version="], page.FindAll("tbody a").Select(x => x.GetAttribute("href")));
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
        page.WaitForAssertion(() => Assert.Equal("Discontinued", page.Find("tbody .badge").TextContent));
        Assert.Equal("according to Invented dates", page.Find("tbody small").TextContent);

        Go("support?state=notknown");
        page.WaitForAssertion(() => Assert.Equal(["In use", "Not known"], page.FindAll("[aria-pressed=true]").Select(x => x.TextContent)));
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
            Summary = CreateSupport(),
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
        Assert.Equal(["Ended, the day is not known", "2025-12-31", "No end announced"], page.FindAll(".facts dd").Select(x => x.TextContent.Trim()));
        Assert.Contains("From your own list.", page.Markup, StringComparison.Ordinal);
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
        layout.FindAll("#settings button")[2].Click();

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

    [Fact]
    public async Task ADecisionCanLastAsLongAsTheCalendar()
    {
        await SignInAsync(Role.Editor);
        ShowFinding(CreateDetail());
        var page = Render<FindingPage>();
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
        Products = ["Orders"],
        Use = FindingUse.InUse,
        Newest = NewestState.Free,
    };

    private async Task SignInAsync(Role role)
    {
        _host.Answers["session"] = (HttpStatusCode.OK, JsonSerializer.Serialize(new SessionInfo("ada", role, null, true), ApiJsonContext.Default.SessionInfo));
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

    private void Answer<T>(string address, T content, params string[] problems) =>
        _host.Answers[address] = (HttpStatusCode.OK, JsonSerializer.Serialize(new Answer<T> { ReadAt = _readAt, Problems = problems, Content = content }, ApiJsonContext.Default.GetTypeInfo(typeof(Answer<T>))!));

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
        Products = ["Orders"],
        Use = FindingUse.InUse,
        Newest = NewestState.Free,
    };

    private static FindingDetail CreateDetail() => new() { Summary = CreateFinding(), OtherNames = [], Containers = [], Applications = [], Bundles = [], Usage = [], Sources = [], NewestBuilds = [] };

    private static Dictionary<FindingUse, int> CreateCounts() => Enum.GetValues<FindingUse>().ToDictionary(x => x, _ => 1);

    private sealed class AnswerHandler : HttpMessageHandler
    {
        /// <summary>By what follows "/api/".</summary>
        public Dictionary<string, (HttpStatusCode Status, string Body)> Answers { get; } = [];

        public List<string> Paths { get; } = [];

        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.PathAndQuery["/api/".Length..];
            Paths.Add(path);
            if (request.Content != null)
            {
                Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
            }

            var (status, body) = Answers.TryGetValue(path, out var answer) ? answer : (HttpStatusCode.NotFound, $$"""{"reason":"No answer for {{path}}"}""");
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, body.StartsWith('<') ? "text/html" : "application/json") };
        }
    }
}
