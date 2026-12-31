using System.Net;
using Microsoft.Extensions.Logging;

namespace Yextly.Vardhall.Plugins.Tests;

public sealed class LogTextTests : HttpMessageHandler, ILogger
{
    private readonly List<string> _lines = [];

    /// <summary>The message is the one of .NET, when a proxy refuses the request. It writes an escaped space as it is when the password also has other letters than the English ones.</summary>
    [Fact]
    public async Task TheLogDoesNotHaveThePasswordOfAProxy()
    {
        using var client = new HttpClient(this, disposeHandler: false);
        using var source = new DailySource<int>("Invented source", new Uri("https://source.example.com/a.json"), _ => [], client, TimeProvider.System, this);

        await Assert.ThrowsAsync<PluginException>(() => source.GetAsync(TestContext.Current.CancellationToken));

        var line = Assert.Single(_lines);
        Assert.Contains("The proxy refused the request with the status 403.", line, StringComparison.Ordinal);
        Assert.Contains("inner http://(hidden)@proxy.example.com:8080/", line, StringComparison.Ordinal);
        Assert.DoesNotContain("grace", line, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", line, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("No address, but a@b.example.com", "No address, but a@b.example.com")]
    [InlineData("https://a.example.com/x@y and http://b:c@d.example.com", "https://a.example.com/x@y and http://(hidden)@d.example.com")]
    public void OnlyWhatIsBeforeTheServerIsHidden(string message, string expected)
    {
        Assert.Equal(expected, LogText.GetMessage(new IOException(message)));
    }

    [Fact]
    public void AProxyWithoutAStatusIsNotRepeatedEither()
    {
        Assert.Equal("The proxy could not be used.", LogText.GetMessage(new HttpRequestException(HttpRequestError.ProxyTunnelError, "http://grace:é secret@proxy.example.com:8080/")));
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        throw new HttpRequestException(HttpRequestError.ProxyTunnelError, "The proxy tunnel request to proxy 'http://grace:é secret@proxy.example.com:8080/' failed with status code '403'.", new IOException("inner http://grace:secret@proxy.example.com:8080/"), HttpStatusCode.Forbidden);

    IDisposable? ILogger.BeginScope<TState>(TState state) => null;

    bool ILogger.IsEnabled(LogLevel logLevel) => true;

    void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => _lines.Add(formatter(state, exception));
}
