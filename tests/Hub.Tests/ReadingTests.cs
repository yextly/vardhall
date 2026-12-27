using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>How the hub is read, and what is said when that does not work.</summary>
public sealed class ReadingTests
{
    private static readonly string[] _addresses =
    [
        "api/overview", "api/vulnerabilities", "api/vulnerability?vulnerability=CVE-2026-1&component=x", "api/products", "api/environments", "api/environment?name=test", "api/search?q=shop",
        "api/search?q=CVE-2026-1", $"api/builds/{Guid.NewGuid()}",
    ];

    [Fact]
    public async Task SimultaneousRequestsReadTheHubOnce()
    {
        await using var host = await TestHost.StartAsync();
        host.Hub.AddBuild("CONTAINER", "registry.example.com/shop", "1.0");
        var gate = new TaskCompletionSource();
        host.Hub.Gate = gate.Task;

        var requests = Enumerable.Range(0, 20).Select(x => host.GetAsync<Overview>("overview")).ToList();
        await Task.Delay(200, TestContext.Current.CancellationToken);
        gate.SetResult();
        await Task.WhenAll(requests);

        // Once for the builds and once for the findings
        Assert.Equal(2, host.Hub.Paths.Count(x => x.StartsWith("/v1/project?", StringComparison.Ordinal)));
        Assert.Single(host.Hub.Paths, x => x.StartsWith("/v1/finding?", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARequestThatIsGivenUpDoesNotStopTheReadingOfTheOthers()
    {
        await using var host = await TestHost.StartAsync();
        var gate = new TaskCompletionSource();
        host.Hub.Gate = gate.Task;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var first = host.Client.GetAsync(new Uri("api/overview", UriKind.Relative), stop.Token);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        var second = host.GetAsync<Overview>("overview");
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        gate.SetResult();

        Assert.Empty((await second).Problems);
        Assert.Single(host.Hub.Paths, x => x.StartsWith("/v1/finding?", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AReadingIsKeptForAShortTimeAndItsTimeIsTold()
    {
        await using var host = await TestHost.StartAsync();
        var start = host.Time.Now;
        await host.GetAsync<Overview>("overview");

        host.Time.Now = start + HubReader.Lifetime - TimeSpan.FromSeconds(1);
        Assert.Equal(start, (await host.GetAsync<Overview>("overview")).ReadAt);

        host.Time.Now = start + HubReader.Lifetime;
        Assert.Equal(host.Time.Now, (await host.GetAsync<Overview>("overview")).ReadAt);
    }

    [Fact]
    public async Task AFailureIsNotKept()
    {
        await using var host = await TestHost.StartAsync();
        host.Hub.Override = _ => FakeHub.Refuse(HttpStatusCode.InternalServerError);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await host.SendAsync("api/overview")).Status);

        host.Hub.Override = _ => null;

        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync("api/overview")).Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "does not accept the API key")]
    [InlineData(HttpStatusCode.Forbidden, "VIEW_PORTFOLIO")]
    [InlineData(HttpStatusCode.InternalServerError, "error 500")]
    [InlineData(HttpStatusCode.OK, "could not be used")]
    public async Task AFailureOfTheHubIsNeverAnEmptyAnswer(HttpStatusCode code, string reason)
    {
        await using var host = await TestHost.StartAsync();
        host.Hub.Override = _ => FakeHub.Refuse(code, "<html>a proxy</html>");

        foreach (var address in _addresses)
        {
            var (status, body) = await host.SendAsync(address);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
            Assert.Contains(reason, body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AHubThatDoesNotAnswerIsSaid()
    {
        await using var host = await TestHost.StartAsync();
        host.Hub.Override = _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection to hub.internal.example.com");

        var (status, body) = await host.SendAsync("api/overview");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Contains("cannot be reached", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheKeyAndTheAddressOfTheHubStayInTheHost()
    {
        await using var host = await TestHost.StartAsync();
        // A server that repeats what it was sent
        host.Hub.Override = x => FakeHub.Refuse(HttpStatusCode.BadGateway, $"Refused: {string.Join(',', x.Headers.GetValues("X-Api-Key"))}");

        foreach (var address in _addresses)
        {
            var (_, body) = await host.SendAsync(address);

            Assert.DoesNotContain(SourcePlugin.SourceKey, body, StringComparison.Ordinal);
            Assert.DoesNotContain("internal.example.com", body, StringComparison.Ordinal);
        }

        Assert.Contains(host.Lines, x => x.Contains("Refused: (key)", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Lines, x => x.Contains(SourcePlugin.SourceKey, StringComparison.Ordinal));
    }

    [Fact]
    public async Task WithoutThePermissionTheFindingsAreNotKnownInsteadOfNone()
    {
        await using var host = await TestHost.StartAsync();
        var shop = host.Hub.AddBuild("CONTAINER", "registry.example.com/shop", "1.0", latest: true, tags: "env:test");
        host.Hub.AddComponent(shop, "Quill", "1.0", "pkg:nuget/Quill@1.0");
        Refuse(host, "/v1/finding");

        var overview = await host.GetAsync<Overview>("overview");
        Assert.Null(overview.Content.FindingsInUse);
        Assert.Contains("VIEW_VULNERABILITY", Assert.Single(overview.Details), StringComparison.Ordinal);

        Assert.Null((await host.GetAsync<FindingList>("vulnerabilities")).Content.Counts);
        Assert.Null((await host.GetAsync<IReadOnlyList<EnvironmentSummary>>("environments")).Content.Single().Findings);
        Assert.Null((await host.GetAsync<EnvironmentDetail>("environment?name=test")).Content.Findings);
        Assert.Null((await host.GetAsync<ProductList>("products")).Content.Containers.Single().FindingsInUse);
        Assert.Null((await host.GetAsync<SearchResult>("search?q=quill")).Content.Components.Single().Versions.Single().Vulnerabilities);
        Assert.Equal(CheckResult.Unknown, (await host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(shop)}")).Content.Components.Single().Result);

        var (status, body) = await host.SendAsync("api/vulnerability?vulnerability=CVE-2026-1&component=x");
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Contains("The vulnerabilities are not known", body, StringComparison.Ordinal);
        Assert.Contains("VIEW_VULNERABILITY", Assert.Single(JsonSerializer.Deserialize(body, ApiJsonContext.Default.Failure)!.Details!), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutThePermissionWhatWasNotCheckedIsNotKnown()
    {
        await using var host = await TestHost.StartAsync();
        var shop = host.Hub.AddBuild("CONTAINER", "registry.example.com/shop", "1.0", tags: "env:test");
        host.Hub.AddComponent(shop, "Quill", "1.0", "pkg:nuget/Quill@1.0");
        Refuse(host, "/v1/violation");

        var overview = await host.GetAsync<Overview>("overview");

        Assert.Equal(0, overview.Content.FindingsInUse);
        Assert.Null(overview.Content.NotCheckedComponents);
        Assert.Null(overview.Content.NotIdentifiedComponents);
        Assert.Equal("A part of the vulnerabilities, or of what could not be checked, is missing or old.", Assert.Single(overview.Problems));
        Assert.Contains("VIEW_POLICY_VIOLATION", Assert.Single(overview.Details), StringComparison.Ordinal);
        Assert.Equal(CheckResult.Unknown, (await host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(shop)}")).Content.Components.Single().Result);
    }

    [Fact]
    public async Task AGapInWhatWasNotCheckedDoesNotDelayTheFindings()
    {
        await using var host = await TestHost.StartAsync();
        AddFindings(host, 2);
        var requests = 0;
        host.Hub.Override = x =>
        {
            if (!x.RequestUri!.AbsolutePath.EndsWith("/violation", StringComparison.Ordinal))
            {
                return null;
            }

            requests++;
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
            response.Headers.Add("X-Total-Count", "1");
            return response;
        };

        var overview = await host.GetAsync<Overview>("overview");

        Assert.Equal(1, requests);
        Assert.Equal(2, overview.Content.FindingsInUse);
        Assert.Null(overview.Content.NotCheckedComponents);
    }

    [Fact]
    public async Task AReadingWithAProblemIsRepeatedSooner()
    {
        await using var host = await TestHost.StartAsync();
        Refuse(host, "/v1/finding");
        Assert.NotEmpty((await host.GetAsync<Overview>("overview")).Problems);

        host.Hub.Override = _ => null;
        host.Time.Now += HubReader.IncompleteLifetime;

        Assert.Empty((await host.GetAsync<Overview>("overview")).Problems);
    }

    [Fact]
    public async Task ALongListOfFindingsIsReadCompletely()
    {
        await using var host = await TestHost.StartAsync();
        AddFindings(host, 250);

        Assert.Equal(250, (await host.GetAsync<Overview>("overview")).Content.FindingsInUse);
    }

    [Fact]
    public async Task AListOfFindingsWithAGapIsReadAgain()
    {
        await using var host = await TestHost.StartAsync();
        AddFindings(host, 250);
        var last = host.Hub.Findings[240];
        host.Hub.Findings[240] = (JsonObject)host.Hub.Findings[0].DeepClone();
        // The second attempt has other pages, and finds the item in its place
        host.Hub.Override = x =>
        {
            if (x.RequestUri!.AbsolutePath.EndsWith("/finding", StringComparison.Ordinal) && !x.RequestUri.Query.Contains("pageSize=100", StringComparison.Ordinal))
            {
                host.Hub.Findings[240] = last;
            }

            return null;
        };

        var overview = await host.GetAsync<Overview>("overview");

        Assert.Equal(250, overview.Content.FindingsInUse);
        Assert.Empty(overview.Problems);
    }

    [Fact]
    public async Task AListOfFindingsWithAGapIsNotShown()
    {
        await using var host = await TestHost.StartAsync();
        AddFindings(host, 250);
        // A finding that moved to another page while reading is there twice, and another one is missing
        host.Hub.Findings[240] = (JsonObject)host.Hub.Findings[0].DeepClone();

        var overview = await host.GetAsync<Overview>("overview");

        Assert.Null(overview.Content.FindingsInUse);
        Assert.Empty(overview.Content.Top);
        Assert.Contains("The vulnerabilities are not known", Assert.Single(overview.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AListOfBuildsWithAGapIsAFailure()
    {
        await using var host = await TestHost.StartAsync();
        var shop = host.Hub.AddBuild("CONTAINER", "registry.example.com/shop", "1.0");
        host.Hub.Server.Projects.Add((JsonObject)shop.DeepClone());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await host.SendAsync("api/overview")).Status);
    }

    [Fact]
    public async Task FindingsOfABuildAddedMeanwhileAreMentioned()
    {
        await using var host = await TestHost.StartAsync();
        var shop = host.Hub.AddBuild("CONTAINER", "registry.example.com/shop", "1.0", tags: "env:test");
        host.Hub.AddFinding(shop, host.Hub.AddComponent(shop, "Quill", "1.0", "pkg:nuget/Quill@1.0"), "CVE-2026-1");
        host.Hub.Server.Projects.Clear();

        var overview = await host.GetAsync<Overview>("overview");

        Assert.Equal(0, overview.Content.FindingsInUse);
        Assert.Single(overview.Problems);
        Assert.Contains("The vulnerabilities of 1 new build are missing", Assert.Single(overview.Details), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ObsoleteAndSuppressedFindingsAreNotAskedFor()
    {
        await using var host = await TestHost.StartAsync();
        await host.GetAsync<Overview>("overview");

        Assert.Contains(host.Hub.Paths, x => x.StartsWith("/v1/finding?showInactive=false&showSuppressed=false&", StringComparison.Ordinal));
    }

    private static void AddFindings(TestHost host, int count)
    {
        var shop = host.Hub.AddBuild("CONTAINER", "registry.example.com/shop", "1.0", tags: "env:test");
        var component = host.Hub.AddComponent(shop, "Quill", "1.0", "pkg:nuget/Quill@1.0");
        for (var i = 0; i < count; i++)
        {
            host.Hub.AddFinding(shop, component, $"CVE-2026-{1000 + i}");
        }
    }

    private static void Refuse(TestHost host, string path) =>
        host.Hub.Override = x => x.RequestUri!.AbsolutePath == $"/api{path}" ? FakeHub.Refuse(HttpStatusCode.Forbidden) : null;
}
