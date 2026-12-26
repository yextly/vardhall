using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Hub.SignIn;

namespace Yextly.Vardhall.Hub.Tests;

public sealed class HostTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("http://0.0.0.0:0")]
    [InlineData("http://[::]:0")]
    [InlineData("http://*:0")]
    [InlineData("http://some-name:0")]
    [InlineData("http://192.0.2.10:0")]
    public async Task AnAddressThatOthersReachIsRefused(string address)
    {
        await using var app = Create("--urls", address);

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => app.StartAsync(Token));

        Assert.Contains("without a sign-in", failure.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--http_ports", "0")]
    [InlineData("--Kestrel:Endpoints:Other:Url", "http://0.0.0.0:0")]
    public async Task TheOtherWaysToSetAnAddressAreRefusedToo(string option, string value)
    {
        await using var app = Create(option, value);

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => app.StartAsync(Token));

        Assert.Contains("without a sign-in", failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutTheSecondFactorAnAddressThatOthersReachIsRefused()
    {
        await using var host = await SignInHost.StartAsync("--environment", "Development", "--second-factor", "false");
        await using var app = CreateWith("--VARDHALL_DATABASE", host.Database.ConnectionString, "--environment", "Development", "--second-factor", "false", "--urls", "http://0.0.0.0:0");

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => app.StartAsync(Token));

        Assert.Contains("without its second factor", failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithASignInOtherAddressesAreAllowed()
    {
        // Not started on such an address, because that asks for a permission on some computers
        await using var app = CreateWith("--VARDHALL_DATABASE", "Host=database.example.com");

        Assert.DoesNotContain(app.Services.GetServices<IConnectionListenerFactory>(), x => x is LoopbackListenerFactory);
    }

    [Theory]
    [InlineData("a second factor", "--second-factor", "false")]
    [InlineData("a second factor", "--sign-in", "none")]
    [InlineData("a second factor", "--environment", "Staging", "--sign-in", "none")]
    [InlineData("no way to sign in", "--sign-in", ",")]
    [InlineData("together", "--environment", "Development", "--sign-in", "none,local")]
    [InlineData("Known: local", "--sign-in", "local,unknown")]
    [InlineData("true or false", "--second-factor", "maybe")]
    [InlineData("--audit-days", "--audit-days", "0")]
    [InlineData("--audit-days", "--audit-days", "-5")]
    [InlineData("--audit-days", "--audit-days", "many")]
    [InlineData("--proxy-network", "--proxy-network", "192.0.2.10")]
    [InlineData("--proxy-network", "--proxy-network", "192.0.2.0/24,proxy")]
    [InlineData("--proxy-network", "--proxy-network", "0.0.0.0/0")]
    [InlineData("--proxy-network", "--proxy-network", "::/0")]
    [InlineData("--proxy-network", "--ForwardedHeaders_Enabled", "true")]
    public void AnUnsafeOrUnclearSignInStopsTheStart(string reason, params string[] options)
    {
        var failure = Assert.Throws<WebHostException>(() => CreateWith(["--VARDHALL_DATABASE", "Host=database.example.com", .. options]));

        Assert.Contains(reason, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutADatabaseThereAreNoAccounts()
    {
        var failure = Assert.Throws<WebHostException>(() => CreateWith());

        Assert.Contains("VARDHALL_DATABASE", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATestInstallationCanGoWithoutTheSecondFactor()
    {
        await using var app = CreateWith("--VARDHALL_DATABASE", "Host=database.example.com", "--environment", "Development", "--second-factor", "false");

        Assert.False(app.Services.GetRequiredService<SignInSettings>().NeedsSecondFactor);
        Assert.Equal(90, app.Services.GetRequiredService<SignInSettings>().AuditDays);
    }

    [Fact]
    public void WithoutAPluginTheHostDoesNotStart()
    {
        var failure = Assert.Throws<WebHostException>(() => WebHost.Create([.. TestHost.WithoutSignIn]));

        Assert.Contains("--plugins", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheOptionForVardhallItselfIsNotTakenForAPlugin()
    {
        Assert.Throws<WebHostException>(() => WebHost.Create(["--hub", "http://127.0.0.1:1", .. TestHost.WithoutSignIn]));
    }

    [Theory]
    [InlineData("https://user:hidden@plugin.example.com")]
    [InlineData("https://plugin.example.com/hidden")]
    [InlineData("https://plugin.example.com?key=hidden")]
    [InlineData("hidden:5100")]
    [InlineData("http://hidden.example.com,http://hidden.example.com/")]
    public void AWrongAddressOfAPluginIsRefusedWithoutRepeatingIt(string address)
    {
        SourcePlugin.SetKey();
        var failure = Assert.Throws<WebHostException>(() => WebHost.Create(["--plugins", address, .. TestHost.WithoutSignIn]));

        Assert.DoesNotContain("hidden", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANameThatOnlyLeadsToThisComputerIsRefused()
    {
        await using var host = await TestHost.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("api/overview", UriKind.Relative));
        request.Headers.Host = "attacker.example.com";

        using var response = await host.Client.SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(host.Hub.Paths);
    }

    [Theory]
    [InlineData("api/overview")]
    [InlineData("api/nothing")]
    [InlineData("findings")]
    [InlineData("app.css")]
    public async Task EveryAnswerAllowsOnlyTheFilesOfThisHost(string address)
    {
        await using var host = await TestHost.StartAsync();

        using var response = await host.Client.GetAsync(new Uri(address, UriKind.Relative), Token);

        var policy = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.StartsWith("default-src 'none'", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-inline", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("'unsafe-eval'", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("http", policy, StringComparison.Ordinal);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Theory]
    [InlineData("")]
    [InlineData("findings")]
    [InlineData("build/018f3f5e-5d0a-7c44-9f3b-5a7c1f0e2d11")]
    public async Task EveryPageStartsFromTheSameFile(string address)
    {
        await using var host = await TestHost.StartAsync();

        var (status, body) = await host.SendAsync(address);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("_framework/blazor.webassembly.js", body, StringComparison.Ordinal);
        Assert.DoesNotContain("https://", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWrongAddressOfTheApiIsNotThePage()
    {
        await using var host = await TestHost.StartAsync();

        var (status, body) = await host.SendAsync("api/nothing");

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Contains("no such address", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    public async Task NothingCanBeChanged(string method)
    {
        await using var host = await TestHost.StartAsync();
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri("api/overview", UriKind.Relative));

        using var response = await host.Client.SendAsync(request, Token);

        Assert.False(response.IsSuccessStatusCode);
        Assert.Empty(host.Hub.Paths);
    }

    private static WebApplication Create(params string[] options) => CreateWith([.. TestHost.WithoutSignIn, .. options]);

    private static WebApplication CreateWith(params string[] options)
    {
        SourcePlugin.SetKey();
        return WebHost.Create(["--plugins", "http://127.0.0.1:1", .. options]);
    }
}
