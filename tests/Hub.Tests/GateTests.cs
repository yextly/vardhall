using System.Net;
using System.Text;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Net.Codecrete.QrCodeGenerator;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;
using Yextly.Vardhall.Web.Client.Pages;
using Yextly.Vardhall.Web.Client.SignIn;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What somebody sees who is not signed in, and what an administrator does in the pages.</summary>
public sealed class GateTests : BunitContext
{
    private static readonly SessionInfo _admin = new("admin", null, true) { Permissions = Access.GetPermissions(Role.Administrator) };
    private static readonly SignInChoice _local = new("local", "User name and password", SignInKind.Password, "sign-in/local");

    private readonly FakeHost _host = new();

    public GateTests()
    {
        Services.AddSingleton<TimeProvider>(new ManualTime());
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<DisplaySettings>();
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
    public void WithoutASessionThePagesAreNotShown()
    {
        _host.Answer<IReadOnlyList<SignInChoice>>("GET sign-in", [_local, new("invented", "The invented company", SignInKind.Redirect, "sign-in/invented")]);

        var page = RenderGate();

        page.WaitForAssertion(() => Assert.Equal("Sign in", page.Find("h1").TextContent));
        Assert.DoesNotContain("The content", page.Markup, StringComparison.Ordinal);
        Assert.Equal("api/sign-in/invented", page.Find("a.button").GetAttribute("href"));
        Assert.Equal("one-time-code", page.Find("input[name=code]").GetAttribute("autocomplete"));
    }

    [Fact]
    public void AfterSigningInThePagesAreShown()
    {
        _host.Answer<IReadOnlyList<SignInChoice>>("GET sign-in", [_local]);
        _host.Answer("POST sign-in/local", new SignInAnswer(SignInStep.Done));
        var page = RenderGate();
        page.WaitForElement("form");
        _host.Answer("GET session", _admin);

        page.Find("input[name=username]").Change("admin");
        page.Find("input[name=password]").Change("violet kettle drifts north");
        page.Find("input[name=code]").Change("123456");
        page.Find("form").Submit();

        page.WaitForAssertion(() => Assert.Equal("The content", page.Markup.Trim()));
        Assert.Contains("\"code\":\"123456\"", _host.Bodies.Single(), StringComparison.Ordinal);
    }

    /// <summary>After the hub was replaced by another version, while the pages stayed open.</summary>
    [Fact]
    public async Task ASessionWithoutClaimsIsNotUnderstood()
    {
        _host.Answer("GET session", new SignInAnswer(SignInStep.Done));
        var state = Services.GetRequiredService<SessionState>();

        await state.LoadAsync();

        Assert.Null(state.Session);
        Assert.Contains("Load the page again", state.Failure, StringComparison.Ordinal);
        Assert.False(state.May(Permissions.RisksRead));
    }

    [Fact]
    public void ARefusedSignInSaysWhyAndForgetsTheCode()
    {
        _host.Answer<IReadOnlyList<SignInChoice>>("GET sign-in", [_local]);
        _host.Fail("POST sign-in/local", HttpStatusCode.Unauthorized, "The password is wrong.");
        var page = RenderGate();
        page.WaitForElement("form");
        page.Find("input[name=code]").Change("123456");

        page.Find("form").Submit();

        page.WaitForAssertion(() => Assert.Equal("The password is wrong.", page.Find("[role=alert]").TextContent));
        Assert.True(string.IsNullOrEmpty(page.Find("input[name=code]").GetAttribute("value")));
    }

    [Fact]
    public void ANewPersonChoosesAPasswordFirst()
    {
        _host.Fail("GET session", HttpStatusCode.Forbidden, "No.");
        _host.Answer("GET set-up", new SetUpInfo("ada", "ABCDEFGH", "otpauth://totp/x", true));
        var page = RenderGate();
        page.WaitForElement("form");
        Assert.Contains("ABCD EFGH", page.Markup, StringComparison.Ordinal);
        Assert.Equal(QrCode.EncodeText("otpauth://totp/x", QrCode.Ecc.Medium).ToGraphicsPath(4), page.Find("svg.qr path:last-child").GetAttribute("d"));

        page.Find("input[name=password]").Change("violet kettle drifts north");
        page.Find("input[name=again]").Change("something else");
        page.Find("form").Submit();

        Assert.Contains("not the same", page.Find("[role=alert]").TextContent, StringComparison.Ordinal);
        Assert.Empty(_host.Bodies);
    }

    [Fact]
    public void InTestModeNobodyIsAskedForACode()
    {
        _host.Fail("GET session", HttpStatusCode.Forbidden, "No.");
        _host.Answer("GET set-up", new SetUpInfo("ada", "ABCDEFGH", "otpauth://totp/x", false));
        var page = RenderGate();

        page.WaitForElement("form");

        Assert.Empty(page.FindAll("input[name=code]"));
        Assert.Empty(page.FindAll("svg.qr"));
        Assert.DoesNotContain("authenticator app:", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("ABCD", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void APersonalLinkIsUsedOnlyWhenThePersonContinues()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo("link#the-token");
        _host.Answer("POST link", new SignInAnswer(SignInStep.SetUp));
        var page = RenderGate();
        Assert.Empty(_host.Bodies);

        page.Find("button").Click();

        page.WaitForAssertion(() => Assert.Contains("the-token", _host.Bodies.Single(), StringComparison.Ordinal));
        page.WaitForAssertion(() => Assert.DoesNotContain("the-token", Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal));
    }

    [Fact]
    public void WhenTheHostDoesNotAnswerNobodyIsAskedToSignIn()
    {
        _host.Fail("GET session", HttpStatusCode.ServiceUnavailable, "The accounts cannot be read.");

        var page = RenderGate();

        page.WaitForAssertion(() => Assert.Contains("cannot be read", page.Markup, StringComparison.Ordinal));
        Assert.Empty(page.FindAll("form"));
    }

    [Fact]
    public void ANewAccountShowsItsLinkOnce()
    {
        var account = new AccountInfo { Id = Guid.NewGuid(), UserName = "admin", Role = Role.Administrator, IsBlocked = false, IsSetUp = true, LastSignIn = null, Providers = ["local"] };
        _host.Answer<IReadOnlyList<AccountInfo>>("GET accounts", [account]);
        _host.Answer("POST accounts", new PersonalLinkInfo("link#abc", DateTimeOffset.UnixEpoch));
        _host.Fail($"PATCH accounts/{account.Id}", HttpStatusCode.Conflict, "This is the last administrator.");
        var page = Render<AccountsPage>();
        page.WaitForElement("tbody tr");

        page.Find("form input").Change("ada");
        page.Find("form").Submit();
        page.WaitForAssertion(() => Assert.Equal("http://localhost/link#abc", page.Find("[role=status] code").TextContent));

        page.FindAll("tbody button")[0].Click();
        page.WaitForAssertion(() => Assert.Contains("last administrator", page.Find("[role=alert]").TextContent, StringComparison.Ordinal));
        Assert.DoesNotContain("link#abc", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void ANewLinkIsMadeOnlyAfterAConfirmation()
    {
        var account = new AccountInfo { Id = Guid.NewGuid(), UserName = "ada", Role = Role.Viewer, IsBlocked = false, IsSetUp = true, LastSignIn = null, Providers = ["local"] };
        _host.Answer<IReadOnlyList<AccountInfo>>("GET accounts", [account]);
        _host.Answer($"POST accounts/{account.Id}/link", new PersonalLinkInfo("link#abc", DateTimeOffset.UnixEpoch));
        var page = Render<AccountsPage>();
        page.WaitForElement("tbody tr");
        void Click(string name) => page.FindAll("tbody button").Single(x => x.TextContent == name).Click();

        Click("New personal link");
        Assert.Contains("ada stop working at once", page.Find("[role=alert]").TextContent, StringComparison.Ordinal);
        Click("Cancel");
        Assert.Empty(page.FindAll("[role=alert]"));
        Assert.DoesNotContain(_host.Requests, x => x.StartsWith("POST", StringComparison.Ordinal));

        Click("New personal link");
        Click("Make the link");
        page.WaitForAssertion(() => Assert.Equal("http://localhost/link#abc", page.Find("[role=status] code").TextContent));
        Assert.Empty(page.FindAll("[role=alert]"));
    }

    [Fact]
    public void TheAuditLogSaysHowLongItIsKept()
    {
        _host.Answer("GET audit", new AuditPage([new AuditLine { Id = 7, Time = DateTimeOffset.UnixEpoch, Actor = "admin", Action = "Signed in", Subject = null, Provider = "local", Address = null }], 90, true));
        _host.Answer("GET audit?before=7", new AuditPage([], 90, false));
        var page = Render<AuditLogPage>();

        page.WaitForAssertion(() => Assert.Contains("the last 90 days", page.Markup, StringComparison.Ordinal));
        page.Find("button").Click();

        page.WaitForAssertion(() => Assert.Empty(page.FindAll("button")));
    }

    private IRenderedComponent<Gate> RenderGate() => Render<Gate>(x => x.AddChildContent("The content"));

    private sealed class FakeHost : HttpMessageHandler
    {
        private readonly Dictionary<string, (HttpStatusCode Status, string Body)> _answers = [];

        public List<string> Bodies { get; } = [];

        public List<string> Requests { get; } = [];

        public void Answer<T>(string request, T body) => _answers[request] = (HttpStatusCode.OK, JsonSerializer.Serialize(body, typeof(T), ApiJsonContext.Default));

        public void Fail(string request, HttpStatusCode status, string reason) => _answers[request] = (status, JsonSerializer.Serialize(new Failure(reason), ApiJsonContext.Default.Failure));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.True(request.Headers.Contains("X-Vardhall-Request"));
            Requests.Add($"{request.Method} {request.RequestUri!.PathAndQuery}");
            if (request.Content != null)
            {
                Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            }

            var (status, body) = _answers.GetValueOrDefault($"{request.Method} {request.RequestUri!.PathAndQuery["/api/".Length..]}", (HttpStatusCode.Unauthorized, """{"reason":"Sign in first."}"""));
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
