using System.Net;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Collector.Tests;

/// <summary>The output of a command often ends in the log of a pipeline.</summary>
public sealed class ProxyPasswordTests : HttpMessageHandler
{
    private const string Expected = "The proxy refused the request with the status 403.";

    private static readonly Uri _address = new("https://hub.example.com/");

    [Fact]
    public async Task NoMessageAboutVardhallHasIt()
    {
        using var client = new HttpClient(this, disposeHandler: false);
        var hub = new VardhallClient(client, _address, "invented-key");

        var exception = await Assert.ThrowsAsync<HubException>(() => hub.ListAsync(ItemPath.Parse("bundles/"), false, TestContext.Current.CancellationToken));

        Assert.EndsWith(Expected, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoMessageAboutDependencyTrackHasIt()
    {
        using var client = new HttpClient(this, disposeHandler: false);
        var hub = new DependencyTrackClient(client, _address, "invented-key");

        var exception = await Assert.ThrowsAsync<HubException>(() => hub.GetListAsync("/v1/policy", TestContext.Current.CancellationToken));

        Assert.EndsWith(Expected, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>.NET says why a SOCKS proxy failed only in the inner exception.</summary>
    [Fact]
    public void AFailureOfASocksProxyHasItsCause()
    {
        var exception = new HttpRequestException(HttpRequestError.ProxyTunnelError, "An error occurred while establishing a connection to the proxy tunnel.", new IOException("Failed to authenticate with http://grace:secret@proxy.example.com."));

        Assert.Equal("The proxy could not be used. Failed to authenticate with http://(hidden)@proxy.example.com.", ConnectionSettings.GetMessage(exception));
    }

    /// <summary>.NET writes an escaped space as it is when the password also has other letters than the English ones.</summary>
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        throw new HttpRequestException(HttpRequestError.ProxyTunnelError, "The proxy tunnel request to proxy 'http://grace:é secret@proxy.example.com:8080/' failed with status code '403'.", null, HttpStatusCode.Forbidden);
}
