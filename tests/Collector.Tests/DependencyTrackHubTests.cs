using System.Net;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Uploads;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class DependencyTrackHubTests : IDisposable
{
    private readonly FakeDependencyTrack _server = new();
    private readonly HttpClient _client;
    private readonly DependencyTrackHub _hub;

    public DependencyTrackHubTests()
    {
        _client = new HttpClient(_server, disposeHandler: false);
        _hub = new DependencyTrackHub(new DependencyTrackClient(_client, new Uri("https://hub.example.com/"), "invented-key"));
    }

    public void Dispose()
    {
        _client.Dispose();
        _server.Dispose();
    }

    [Fact]
    public async Task TheReasonHasNoKeyAndNoAddress()
    {
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("invented-key was sent to https://hub.example.com/api") };

        Assert.Equal("(key) was sent to https://(address)/api", (await FailAsync()).Reason);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "token": 5 }""")]
    [InlineData("<html>")]
    [InlineData("""{ "token": "a", "token": "b" }""")]
    public async Task AnUnexpectedAnswerIsAFailureThatDoesNotPassByItself(string content)
    {
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) };

        var problem = await FailAsync();

        Assert.Contains("Is this", problem.Message, StringComparison.Ordinal);
        Assert.False(problem.CanPassByItself);
    }

    [Fact]
    public async Task ALineIsLookedUpOnlyWhereDependencyTrackAnswers()
    {
        // A proxy or a wrong address says 404 too, and must not count as a new build
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("<html>Not found</html>") };

        await FailAsync("2.0");

        Assert.EndsWith("/project/lookup", Assert.Single(_server.Requests).RequestUri!.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AListWithoutItsLengthIsNotCalledIncomplete()
    {
        using var handler = new FakeDependencyTrack { Override = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""[{ "uuid": "a" }]""") } };
        using var http = new HttpClient(handler);
        var client = new DependencyTrackClient(http, new Uri("https://hub.example.com"), "invented-key");

        var problem = await Assert.ThrowsAsync<HubException>(() => client.GetListAsync("/v1/project", TestContext.Current.CancellationToken));

        Assert.False(problem.IsIncomplete);
        Assert.Contains("X-Total-Count", problem.Message, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task AListThatAlwaysRepeatsItsFirstPageEnds()
    {
        var items = string.Join(",", Enumerable.Range(0, 100).Select(x => $$"""{ "uuid": "{{x}}" }"""));
        using var handler = new FakeDependencyTrack();
        handler.Override = _ =>
        {
            Assert.InRange(handler.Requests.Count, 1, 20);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"[{items}]") };
            response.Headers.Add("X-Total-Count", "250");
            return response;
        };
        using var http = new HttpClient(handler);
        var client = new DependencyTrackClient(http, new Uri("https://hub.example.com"), "invented-key");

        var problem = await Assert.ThrowsAsync<HubException>(() => client.GetListAsync("/v1/project", TestContext.Current.CancellationToken));

        Assert.True(problem.IsIncomplete);
    }

    [Fact]
    public async Task TheReasonOfARefusalIsOnOneLine()
    {
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{ "title": "Invalid", "detail": "Schema validation failed", "errors": ["$.components[0]: name\nis missing"] }"""),
        };

        var problem = await FailAsync();

        Assert.Single(_server.Requests);
        Assert.Contains("Schema validation failed $.components[0]: name is missing", problem.Message, StringComparison.Ordinal);
        Assert.Equal("Schema validation failed $.components[0]: name is missing", problem.Reason);
    }

    [Theory]
    [InlineData("<html>Bad gateway</html>", "html")]
    [InlineData("[]", "[]")]
    public async Task AnAnswerWithoutAReasonIsNotShown(string content, string hidden)
    {
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(content) };

        var problem = await FailAsync();

        Assert.DoesNotContain(hidden, problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("no access")]
    [InlineData("""{ "detail": "a", "detail": "b" }""")]
    [InlineData("""{ "invented": [{ "line": 1 }] }""")]
    public async Task AReasonInAnUnknownFormIsShownAsItIs(string content)
    {
        _server.Override = _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(content) };
            response.Content.Headers.ContentType!.CharSet = "invented";
            return response;
        };

        var problem = await FailAsync();

        Assert.Contains(content, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALongReasonIsCut()
    {
        _server.Override = _ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(new string('x', 100_000)) };

        var problem = await FailAsync();

        Assert.InRange(problem.Message.Length, 500, 1000);
    }

    [Theory]
    [InlineData("https://user:invented-password@hub.example.com")]
    [InlineData("https://hub.example.com/?a=invented-password")]
    [InlineData("https://hub.example.com/#invented-password")]
    public void AnAddressThatCouldShowAPasswordIsRejected(string address)
    {
        foreach (var problem in new[] { Assert.Throws<HubException>(() => DependencyTrackConnection.Open(address)), Assert.Throws<HubException>(() => VardhallConnection.Open(address)) })
        {
            Assert.DoesNotContain("invented-password", problem.Message, StringComparison.Ordinal);
            Assert.Contains("cannot have", problem.Message, StringComparison.Ordinal);
        }
    }

    private Task<HubException> FailAsync(string? line = null)
    {
        var content = """{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": "application" } }, "components": [{ "name": "a" }] }"""u8.ToArray();
        return Assert.ThrowsAsync<HubException>(() => _hub.UploadAsync(SbomUpload.Create(content, "shop", "1.0", false, line), TestContext.Current.CancellationToken));
    }
}
