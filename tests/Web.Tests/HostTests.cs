using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Collector.Hub;

namespace Yextly.Vardhall.Web.Tests;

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

        Assert.Contains("no sign-in", failure.ToString(), StringComparison.Ordinal);
        Assert.Contains("--behind-sign-in true", failure.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--http_ports", "0")]
    [InlineData("--Kestrel:Endpoints:Other:Url", "http://0.0.0.0:0")]
    public async Task TheOtherWaysToSetAnAddressAreRefusedToo(string option, string value)
    {
        await using var app = Create(option, value);

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => app.StartAsync(Token));

        Assert.Contains("no sign-in", failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASignInInFrontAllowsOtherAddresses()
    {
        // Not started on such an address, because that asks for a permission on some computers
        await using var app = Create("--behind-sign-in", "true");

        Assert.DoesNotContain(app.Services.GetServices<IConnectionListenerFactory>(), x => x is LoopbackListenerFactory);
    }

    [Fact]
    public void AnUnclearAnswerAboutTheSignInStopsTheStart()
    {
        var failure = Assert.Throws<WebHostException>(() => Create("--behind-sign-in", "maybe"));

        Assert.Contains("true or false", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutAHubTheHostDoesNotStart()
    {
        var failure = Assert.Throws<WebHostException>(() => WebHost.Create([]));

        Assert.Contains("--hub", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAddressWithAPasswordIsRefusedWithoutRepeatingIt()
    {
        var failure = Assert.Throws<HubException>(() => WebHost.Create(["--hub", "https://user:hidden@hub.example.com"]));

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

    [Fact]
    public async Task BehindASignInAnyNameIsAccepted()
    {
        await using var host = await TestHost.StartAsync("--behind-sign-in", "true");
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("api/overview", UriKind.Relative));
        request.Headers.Host = "vardhall.example.com";

        using var response = await host.Client.SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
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

    private static WebApplication Create(params string[] options)
    {
        Environment.SetEnvironmentVariable(HubConnection.KeyVariable, TestHost.Key);
        return WebHost.Create(["--hub", TestHost.HubAddress, .. options]);
    }
}
