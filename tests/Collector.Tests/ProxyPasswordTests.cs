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

    /// <summary>.NET writes an escaped space as it is when the password also has other letters than the English ones.</summary>
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        throw new HttpRequestException(HttpRequestError.ProxyTunnelError, "The proxy tunnel request to proxy 'http://grace:é secret@proxy.example.com:8080/' failed with status code '403'.", null, HttpStatusCode.Forbidden);
}
