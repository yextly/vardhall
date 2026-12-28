using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Tests;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What an environment runs without an SBOM in the hub. No build can say it.</summary>
public sealed class RunningContainerTests
{
    private const string Test = "cluster-a/quillfern/test";

    [Fact]
    public async Task AnEnvironmentAppearsAlthoughTheHubKnowsNoneOfItsContainers()
    {
        await using var host = await CommandHost.StartAsync();
        await MarkAsync(host.Client, [Environment(Test, null, (EnvironmentFile.Shop, "2.0"))]);

        var environment = Assert.Single(await GetAsync<IReadOnlyList<EnvironmentSummary>>(host.Client, "environments"));
        Assert.Equal((Test, 0, 1), (environment.Name, environment.Containers, environment.Missing));
        // None would look like an answer
        Assert.Null(environment.Findings);
        Assert.Null(environment.UncheckedComponents);

        var detail = await GetAsync<EnvironmentDetail>(host.Client, $"environment?name={Uri.EscapeDataString(Test)}");
        Assert.Equal(EnvironmentFile.Shop, Assert.Single(detail.Missing).Build.Name);
        Assert.Null(detail.Findings);

        var overview = await GetAsync<Overview>(host.Client, "overview");
        Assert.Equal((1, 1, (int?)null), (overview.Environments, overview.MissingTotal, overview.FindingsInUse));
        var missing = Assert.Single(overview.Missing);
        Assert.Equal([Test], missing.Environments);
        Assert.Empty(missing.Bundles);
    }

    [Fact]
    public async Task TheListDoesNotSayZeroWhereNothingWasChecked()
    {
        await using var host = await CommandHost.StartAsync();
        host.Hub.AddBuild("CONTAINER", EnvironmentFile.Ingress, "1.0", tags: "env:other");
        await MarkAsync(host.Client, [Environment(Test, null, (EnvironmentFile.Shop, "2.0")), Environment("other", null, (EnvironmentFile.Ingress, "1.0"))]);

        Assert.Null((await GetAsync<FindingList>(host.Client, $"vulnerabilities?environment={Uri.EscapeDataString(Test)}")).Counts);
        Assert.Null((await GetAsync<FindingList>(host.Client, "vulnerabilities")).Counts);
        Assert.NotNull((await GetAsync<FindingList>(host.Client, "vulnerabilities?environment=other")).Counts);
    }

    [Fact]
    public async Task WhatNobodyUsesDoesNotMakeItZeroEither()
    {
        await using var host = await CommandHost.StartAsync();
        var newest = host.Hub.AddBuild("APPLICATION", "Orders", "2.0", latest: true);
        host.Hub.AddFinding(newest, host.Hub.AddComponent(newest, "Quill", "1.0", "pkg:nuget/Quill@1.0"), "CVE-2026-1");
        await MarkAsync(host.Client, [Environment(Test, null, (EnvironmentFile.Shop, "2.0"))]);

        Assert.Null((await GetAsync<FindingList>(host.Client, "vulnerabilities?use=InUse")).Counts);
        Assert.Single((await GetAsync<FindingList>(host.Client, "vulnerabilities?use=Newest")).Items);
    }

    [Fact]
    public async Task ABuildInUseWhoseUploadFailedIsNotZero()
    {
        await using var host = await CommandHost.StartAsync();
        var build = host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0", tags: $"env:{Test}");
        build["classifier"] = null;
        build["lastBomImport"] = null;
        host.Hub.AddBuild("CONTAINER", EnvironmentFile.Ingress, "1.0", tags: "env:other");

        Assert.Null((await GetAsync<FindingList>(host.Client, $"vulnerabilities?environment={Uri.EscapeDataString(Test)}")).Counts);
        Assert.Null((await GetAsync<Overview>(host.Client, "overview")).FindingsInUse);
    }

    [Fact]
    public async Task WhatAClusterSharesIsMissingInEachOfItsEnvironments()
    {
        await using var host = await CommandHost.StartAsync();
        host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0");
        await MarkAsync(host.Client, [Environment("Cluster-A", null, (EnvironmentFile.Ingress, "3.0")), Environment(Test, "Cluster-A", (EnvironmentFile.Shop, "2.0"))]);

        var missing = Assert.Single((await GetAsync<Overview>(host.Client, "overview")).Missing);

        Assert.Equal((EnvironmentFile.Ingress, "3.0"), (missing.Build.Name, missing.Build.Version));
        Assert.Equal(["cluster-a", Test], missing.Environments);
    }

    [Fact]
    public async Task AContainerThatABundleListsTooIsThereOnce()
    {
        await using var host = await CommandHost.StartAsync();
        host.Hub.Server.AddBundle("Suite", "1.0", (EnvironmentFile.Shop, "2.0", []));
        await MarkAsync(host.Client, [Environment(Test, null, (EnvironmentFile.Shop.ToUpperInvariant(), "2.0"))]);

        var missing = Assert.Single((await GetAsync<Overview>(host.Client, "overview")).Missing);

        Assert.Equal([Test], missing.Environments);
        Assert.Equal("Suite", Assert.Single(missing.Bundles).Name);
    }

    [Fact]
    public async Task ADryRunRemembersNothing()
    {
        await using var host = await CommandHost.StartAsync();
        await MarkAsync(host.Client, [Environment(Test, null, (EnvironmentFile.Shop, "2.0"))], isDryRun: true);

        Assert.Empty(await GetAsync<IReadOnlyList<EnvironmentSummary>>(host.Client, "environments"));
    }

    [Fact]
    public async Task AContainerIsForgottenWhenItsSbomComes()
    {
        await using var host = await CommandHost.StartAsync();
        await MarkAsync(host.Client, [Environment(Test, null, (EnvironmentFile.Shop, "2.0"))]);
        host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0");

        Assert.Empty((await GetAsync<Overview>(host.Client, "overview")).Missing);
        // It still runs something, and nothing says yet that this is the build
        Assert.Equal(0, Assert.Single(await GetAsync<IReadOnlyList<EnvironmentSummary>>(host.Client, "environments")).Missing);
    }

    [Fact]
    public async Task TheDatabaseKeepsWhatTheLastRunFound()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        var keys = new Dictionary<KeyPurpose, string>();
        foreach (var purpose in new[] { KeyPurpose.Mark, KeyPurpose.Read })
        {
            keys[purpose] = (await administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest($"tests {purpose}", purpose, new DateOnly(2026, 6, 1)))).Key;
        }

        async Task<IEnumerable<string>> GetMissingAsync()
        {
            // A reading is kept for a while
            host.Time.Now = host.Time.Now.AddMinutes(6);
            var overview = await GetAsync<Overview>(host.Client, "overview", keys[KeyPurpose.Read]);
            return overview.Missing.SelectMany(x => x.Environments.Select(e => $"{e} {x.Build.Version}")).Order(StringComparer.Ordinal);
        }

        Task<JsonObject> RunAsync(JsonObject[] environments, params string[] removed) => MarkAsync(host.Client, environments, removed, keys[KeyPurpose.Mark]);

        await RunAsync([Environment("one", null, (EnvironmentFile.Shop, "1.0")), Environment("two", null, (EnvironmentFile.Shop, "1.0"))]);
        await RunAsync([Environment("one", null, (EnvironmentFile.Shop, "1.0")), Environment("two", null, (EnvironmentFile.Shop, "1.0"))]);
        await host.RestartAsync();
        Assert.Equal(["one 1.0", "two 1.0"], await GetMissingAsync());

        // What an incomplete file does not list can still run. Without a file, nothing changes
        await RunAsync([Environment("one", null, (EnvironmentFile.Shop, "2.0"))]);
        await RunAsync([Environment("two", null, isComplete: false, (EnvironmentFile.Shop, "2.0"))]);
        Assert.Equal(["one 2.0", "two 1.0", "two 2.0"], await GetMissingAsync());

        // Not known to be removed before, although no build has its tag
        var result = await RunAsync([Environment("one", null, (EnvironmentFile.Shop, "2.0"))], "Two", "three");
        Assert.Equal(["three"], result["alreadyRemoved"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.Equal(["one 2.0"], await GetMissingAsync());

        // The database does not take every character
        await RunAsync([Environment("one\0", null, (EnvironmentFile.Shop, "3.0\0"))]);
        Assert.Equal(["one 2.0", "one? 3.0?"], await GetMissingAsync());
    }

    private static JsonObject Environment(string name, string? cluster, params (string Name, string Version)[] containers) => Environment(name, cluster, isComplete: true, containers);

    private static JsonObject Environment(string name, string? cluster, bool isComplete, params (string Name, string Version)[] containers) => new()
    {
        ["name"] = name,
        ["cluster"] = cluster,
        ["timestamp"] = "2026-01-01T12:00:00Z",
        ["isComplete"] = isComplete,
        ["containers"] = new JsonArray([.. containers.Select(x => new JsonObject { ["name"] = x.Name, ["version"] = x.Version })]),
    };

    private static async Task<JsonObject> MarkAsync(HttpClient client, JsonObject[] environments, string[]? removed = null, string key = "invented", bool isDryRun = false)
    {
        var content = new JsonObject
        {
            ["environments"] = new JsonArray([.. environments]),
            ["removed"] = new JsonArray([.. (removed ?? []).Select(x => JsonValue.Create(x))]),
            ["maximumAgeDays"] = 2,
            ["deactivateApplications"] = false,
            ["isDryRun"] = isDryRun,
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/marks") { Content = new StringContent(content.ToJsonString(), Encoding.UTF8, "application/json") };
        return JsonNode.Parse(await SendAsync(client, request, key))!.AsObject();
    }

    private static async Task<T> GetAsync<T>(HttpClient client, string address, string key = "invented")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/{address}");
        var type = (System.Text.Json.Serialization.Metadata.JsonTypeInfo<Answer<T>>)ApiJsonContext.Default.GetTypeInfo(typeof(Answer<T>))!;
        return System.Text.Json.JsonSerializer.Deserialize(await SendAsync(client, request, key), type)!.Content;
    }

    private static async Task<string> SendAsync(HttpClient client, HttpRequestMessage request, string key)
    {
        request.Headers.Add(SignIn.SignInApi.RequestHeader, "1");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode} {body}");
        return body;
    }
}
