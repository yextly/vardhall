using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yextly.Vardhall.EndOfLifePlugin;
using Yextly.Vardhall.Hub.Tests;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Plugins.Tests;

public sealed class EndOfLifePluginTests : PluginContractTests, IDisposable
{
    private const string Id = "endoflife-date";
    private const string Address = "http://dates.internal.example.com/full";

    private readonly FakeSource _source = new();
    private readonly ManualTime _clock = new();
    private readonly LogLines _log = new();

    public void Dispose()
    {
        _source.Dispose();
        _log.Dispose();
    }

    private protected override Task<TestedPlugin> StartAsync() => TestedPlugin.StartAsync(
        PluginWebHost.Create([.. TestedPlugin.Options, "--endoflife-date", Address], services =>
        {
            services.AddSingleton<HttpMessageHandler>(_source);
            services.AddSingleton<TimeProvider>(_clock);
            services.AddLogging(x => x.ClearProviders().AddProvider(_log));
        }),
        () => _source.Status = HttpStatusCode.InternalServerError,
        () => _source.BlockAsync(),
        "internal.example.com");

    private static Task<List<LifecyclePart>> ReadAsync(TestedPlugin plugin) =>
        TestedPlugin.ReadAsync(plugin.Lifecycle.GetProducts(new ProductsRequest { PluginId = Id }, TestedPlugin.Headers()));

    [Fact]
    public async Task ItGivesWhatTheSourceKnows()
    {
        await using var plugin = await StartAsync();

        var parts = await ReadAsync(plugin);

        Assert.Equal(3, parts.Count);
        Assert.Equal(_clock.Now, parts[0].Validity.ConfirmedAt.ToDateTimeOffset());
        Assert.Equal(
            new LifecycleProduct
            {
                Id = "example-os",
                Name = "Example OS",
                Aliases = { "example" },
                PolicyLink = "https://os.example.com/releases",
                SourceLink = "https://dates.example.com/example-os",
                Cpes = { "cpe:2.3:o:example:os" },
                IsOperatingSystem = true,
                Releases =
                {
                    new LifecycleRelease
                    {
                        Version = "24.04",
                        Name = "24.04 'Example'",
                        ActiveSupport = new SupportEnd { LastDay = "2025-01-31", HasEnded = true },
                        SecuritySupport = new SupportEnd { LastDay = "2029-05-31" },
                        ExtendedSupport = new SupportEnd { LastDay = "2034-04-25" },
                        LatestVersion = "24.04.3",
                        ReleaseNotesLink = "https://os.example.com/notes",
                    },
                },
            },
            parts[1].Product);
        Assert.Equal(
            new LifecycleProduct
            {
                Id = "example-runtime",
                Name = "Example Runtime",
                Purls = { "pkg:nuget/Example.Runtime" },
                Releases =
                {
                    // No end is announced, and an end without a day. They must not look the same
                    new LifecycleRelease { Version = "9", Name = "9", SecuritySupport = new SupportEnd() },
                    new LifecycleRelease { Version = "8", Name = "8", SecuritySupport = new SupportEnd { HasEnded = true } },
                },
            },
            parts[2].Product);
    }

    [Fact]
    public async Task TheSourceIsAskedOnceADayAndOnlyWhetherSomethingChanged()
    {
        await using var plugin = await StartAsync();
        await Task.WhenAll(ReadAsync(plugin), ReadAsync(plugin), ReadAsync(plugin));
        _clock.Now += TimeSpan.FromHours(23);
        // What is left of the day
        Assert.Equal(TimeSpan.FromHours(1), (await ReadAsync(plugin))[0].Validity.ValidFor.ToTimeSpan());
        Assert.Equal([HttpStatusCode.OK], _source.Answers);

        _clock.Now += TimeSpan.FromHours(1);
        var parts = await ReadAsync(plugin);

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.NotModified], _source.Answers);
        Assert.Equal(_clock.Now, parts[0].Validity.ConfirmedAt.ToDateTimeOffset());
        Assert.Equal(2, parts.Count(x => x.PartCase == LifecyclePart.PartOneofCase.Product));
    }


    [Fact]
    public async Task AChangeIsTakenOver()
    {
        await using var plugin = await StartAsync();
        await ReadAsync(plugin);

        _source.Change(x => x["result"]![1]!["releases"]![0]!["eolFrom"] = "2027-01-31");
        _clock.Now += DailySource.Lifetime;
        var parts = await ReadAsync(plugin);

        Assert.Equal("2027-01-31", parts[2].Product.Releases[0].SecuritySupport.LastDay);
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK], _source.Answers);
    }

    [Theory]
    [InlineData("status")]
    [InlineData("connection")]
    [InlineData("redirect")]
    [InlineData("content")]
    [InlineData("a date")]
    [InlineData("no state")]
    [InlineData("no products")]
    [InlineData("half of the products")]
    [InlineData("another version")]
    [InlineData("an empty product")]
    [InlineData("an empty release")]
    [InlineData("an empty identifier")]
    [InlineData("the same release twice")]
    public async Task TheLastGoodDatesStayWithTheirAge(string problem)
    {
        await using var plugin = await StartAsync();
        await ReadAsync(plugin);
        var firstTime = _clock.Now;

        switch (problem)
        {
            case "status": _source.Status = HttpStatusCode.TooManyRequests; break;
            case "redirect": _source.Status = HttpStatusCode.Redirect; break;
            case "connection": _source.IsDown = true; break;
            case "content": _source.Content = "<html>"; break;
            case "a date": _source.Change(x => x["result"]![1]!["releases"]![0]!["eolFrom"] = "soon"); break;
            case "no state": _source.Change(x => x["result"]![1]!["releases"]![0]!.AsObject().Remove("isEol")); break;
            case "no products": _source.Change(x => (x["result"], x["total"]) = (new JsonArray(), 0)); break;
            case "half of the products": _source.Change(x => x["result"]!.AsArray().RemoveAt(0)); break;
            case "an empty product": _source.Change(x => x["result"]![0] = null); break;
            case "an empty release": _source.Change(x => x["result"]![1]!["releases"]![0] = null); break;
            case "an empty identifier": _source.Change(x => x["result"]![1]!["identifiers"]![0] = null); break;
            case "the same release twice": _source.Change(x => x["result"]![1]!["releases"]![1]!["name"] = "9"); break;
            case "another version": _source.Change(x => x["schema_version"] = "2.0.0"); break;
            default: Assert.Fail("There is no such problem."); break;
        }

        _clock.Now += DailySource.Lifetime;
        var parts = await ReadAsync(plugin);
        await ReadAsync(plugin);

        Assert.Equal(firstTime, parts[0].Validity.ConfirmedAt.ToDateTimeOffset());
        Assert.Equal(DailySource.PauseAfterFailure, parts[0].Validity.ValidFor.ToTimeSpan());
        Assert.Contains("The support dates are from 2026-01-01.", parts[1].Problem, StringComparison.Ordinal);
        Assert.DoesNotContain("example.com", parts[1].Problem, StringComparison.Ordinal);
        Assert.Equal(2, parts.Count(x => x.PartCase == LifecyclePart.PartOneofCase.Product));
        Assert.Equal(2, _source.Requests);

        // It works again, and says so
        _source.Reset();
        _clock.Now += DailySource.PauseAfterFailure;
        parts = await ReadAsync(plugin);
        Assert.Equal(_clock.Now, parts[0].Validity.ConfirmedAt.ToDateTimeOffset());
        Assert.DoesNotContain(parts, x => x.PartCase == LifecyclePart.PartOneofCase.Problem);
    }

    /// <summary>With the real way to the source, because the fake one unpacks nothing.</summary>
    [Theory]
    [InlineData("gzip")]
    [InlineData("br")]
    public async Task AnAnswerThatCannotBeUnpackedIsNotUsed(string encoding)
    {
        var isDamaged = false;
        await using var server = WebApplication.CreateSlimBuilder(TestedPlugin.Options).Build();
        server.MapGet("/full", (HttpContext context) =>
        {
            if (isDamaged)
            {
                context.Response.Headers.ContentEncoding = encoding;
            }

            return isDamaged ? "<html>Not packed at all</html>" : FakeSource.Products;
        });
        await server.StartAsync(TestContext.Current.CancellationToken);
        var app = PluginWebHost.Create([.. TestedPlugin.Options, "--endoflife-date", $"{server.Urls.Single()}/full"], services => services.AddSingleton<TimeProvider>(_clock));
        await using var plugin = await TestedPlugin.StartAsync(app, () => { }, () => Task.CompletedTask);
        await ReadAsync(plugin);

        isDamaged = true;
        _clock.Now += DailySource.Lifetime;
        var parts = await ReadAsync(plugin);

        Assert.NotEmpty(parts[1].Problem);
        Assert.Equal(2, parts.Count(x => x.PartCase == LifecyclePart.PartOneofCase.Product));
    }

    public static TheoryData<string, SourceFailureKind, int?> Causes => new()
    {
        { "name", SourceFailureKind.NameNotFound, null },
        { "connection", SourceFailureKind.NoConnection, null },
        { "end", SourceFailureKind.NoConnection, null },
        { "certificate", SourceFailureKind.NoSecureConnection, null },
        { "proxy", SourceFailureKind.Proxy, 403 },
        { "timeout", SourceFailureKind.Timeout, null },
        { "status", SourceFailureKind.HttpStatus, 503 },
        { "content", SourceFailureKind.UnusableAnswer, null },
    };

    [Theory]
    [MemberData(nameof(Causes))]
    public async Task AFailureHasItsCauseWithOrWithoutOlderDates(string problem, SourceFailureKind kind, int? status)
    {
        await using var plugin = await StartAsync();
        Break(problem);

        var failure = SourceFailures.Read((await Assert.ThrowsAsync<RpcException>(() => ReadAsync(plugin))).Trailers)!;
        Assert.Equal(("endoflife.date", kind, status), (failure.Source, failure.Kind, failure.HasHttpStatus ? failure.HttpStatus : null));
        Assert.Equal((_clock.Now, _clock.Now + DailySource.PauseAfterFailure), (failure.AttemptedAt.ToDateTimeOffset(), failure.NextAttemptAt.ToDateTimeOffset()));
        Assert.DoesNotContain("example.com", failure.ToString(), StringComparison.Ordinal);

        _source.Reset();
        _clock.Now += DailySource.PauseAfterFailure;
        Assert.DoesNotContain(await ReadAsync(plugin), x => x.PartCase == LifecyclePart.PartOneofCase.Failure);

        Break(problem);
        _clock.Now += DailySource.Lifetime;
        var parts = await ReadAsync(plugin);
        Assert.Equal((kind, _clock.Now), (parts[2].Failure.Kind, parts[2].Failure.AttemptedAt.ToDateTimeOffset()));
        Assert.Equal(2, parts.Count(x => x.PartCase == LifecyclePart.PartOneofCase.Product));
    }

    private void Break(string problem)
    {
        switch (problem)
        {
            case "name": _source.Error = new HttpRequestException(HttpRequestError.NameResolutionError, Address); break;
            case "connection": _source.Error = new HttpRequestException(HttpRequestError.ConnectionError, Address); break;
            case "end": _source.Error = new HttpRequestException(HttpRequestError.ResponseEnded, Address); break;
            case "certificate": _source.Error = new HttpRequestException(HttpRequestError.SecureConnectionError, Address); break;
            case "proxy": _source.Error = new HttpRequestException(HttpRequestError.ProxyTunnelError, Address, null, HttpStatusCode.Forbidden); break;
            case "timeout": _source.Error = new TaskCanceledException(Address, new TimeoutException()); break;
            case "status": _source.Status = HttpStatusCode.ServiceUnavailable; break;
            case "content": _source.Content = "<html>"; break;
            default: Assert.Fail("There is no such problem."); break;
        }
    }

    [Fact]
    public async Task WithoutAnyDatesItFailsAndDoesNotAskAllTheTime()
    {
        _source.IsDown = true;
        await using var plugin = await StartAsync();

        for (var i = 0; i < 3; i++)
        {
            var failure = await Assert.ThrowsAsync<RpcException>(() => ReadAsync(plugin));
            Assert.Equal(StatusCode.Unavailable, failure.StatusCode);
        }

        Assert.Equal(1, _source.Requests);
    }




    [Theory]
    [InlineData("--endoflife-date", "endoflife.date")]
    [InlineData("--endoflife-date", "file:///dates.json")]
    [InlineData("--endoflife-date", "https://user:password@example.com/full")]
    public void AWrongOptionStopsTheStart(string option, string value) => Assert.Throws<PluginException>(() => PluginWebHost.Create([.. TestedPlugin.Options, option, value]));

    /// <summary>Answers as endoflife.date does, with a version tag.</summary>
    private sealed class FakeSource : HttpMessageHandler
    {
        public const string Products = """
            {
              "schema_version": "1.2.1", "generated_at": "2026-01-01T03:00:00+00:00", "total": 2,
              "result": [
                {
                  "name": "example-os", "label": "Example OS", "category": "os", "aliases": ["example"],
                  "links": { "icon": null, "html": "https://dates.example.com/example-os", "releasePolicy": "https://os.example.com/releases" },
                  "identifiers": [{ "type": "cpe", "id": "cpe:2.3:o:example:os" }, { "type": "repology", "id": "example" }],
                  "releases": [{
                    "name": "24.04", "label": "24.04 'Example'", "isEol": false, "eolFrom": "2029-05-31", "isEoas": true, "eoasFrom": "2025-01-31",
                    "isEoes": false, "eoesFrom": "2034-04-25", "latest": { "name": "24.04.3", "date": "2025-08-07", "link": "https://os.example.com/notes" }
                  }]
                },
                {
                  "name": "example-runtime", "label": "Example Runtime", "category": "framework",
                  "identifiers": [{ "type": "purl", "id": "pkg:nuget/Example.Runtime" }],
                  "releases": [{ "name": "9", "label": "9", "isEol": false, "eolFrom": null }, { "name": "8", "label": "8", "isEol": true, "eolFrom": null }]
                }
              ]
            }
            """;

        private readonly TaskCompletionSource _isGivenUp = new();
        private bool _isBlocked;
        private int _version = 1;

        public string Content { get; set; } = Products;

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public bool IsDown { get; set; }

        public Exception? Error { get; set; }

        public int Requests { get; private set; }

        public List<HttpStatusCode> Answers { get; } = [];

        public void Change(Action<JsonNode> change)
        {
            var content = JsonNode.Parse(Content)!;
            change(content);
            Content = content.ToJsonString();
            _version++;
        }

        public void Reset() => (Content, Status, IsDown, Error, _version) = (Products, HttpStatusCode.OK, false, null, _version + 1);

        public Task BlockAsync()
        {
            _isBlocked = true;
            return _isGivenUp.Task;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(Address, request.RequestUri?.AbsoluteUri);
            Requests++;
            if (_isBlocked)
            {
                await using var registration = cancellationToken.Register(() => _isGivenUp.TrySetResult());
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            if (Error != null)
            {
                throw Error;
            }

            if (IsDown)
            {
                throw new HttpRequestException($"No connection to {Address}");
            }

            // Something that is not JSON comes with a new version too
            var tag = new EntityTagHeaderValue($"\"{_version}-{Content.Length}\"", isWeak: true);
            var status = Status == HttpStatusCode.OK && request.Headers.IfNoneMatch.Contains(tag) ? HttpStatusCode.NotModified : Status;
            Answers.Add(status);
            return new HttpResponseMessage(status)
            {
                Headers = { ETag = tag },
                Content = new ByteArrayContent(status == HttpStatusCode.OK ? Encoding.UTF8.GetBytes(Content) : []),
            };
        }
    }
}
