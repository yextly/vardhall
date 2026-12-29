using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Collector.Tests;
using EnvironmentFile = Yextly.Vardhall.Collector.Tests.EnvironmentFile;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What an environment runs without an SBOM in the hub. No build can say it.</summary>
public sealed class RunningContainerTests
{
    private const string Test = "cluster-a/quillfern/test";

    private static readonly DateTimeOffset _fileTime = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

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
    public async Task AnEnvironmentSaysFromWhenItsDataAre()
    {
        await using var host = await CommandHost.StartAsync();
        host.Hub.AddBuild("CONTAINER", EnvironmentFile.Ingress, "1.0", tags: "env:from-before");
        host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0");
        await MarkAsync(host.Client, [Environment("Test", null, (EnvironmentFile.Shop, "2.0")), Environment("broken", null, isComplete: false, (EnvironmentFile.Shop, "2.0"))]);

        // Of an incomplete file, and of one from before this was kept, nobody knows it
        Assert.Equal([("broken", null, false), ("from-before", null, false), ("test", _fileTime, false)], await GetAgesAsync());
        var overview = await GetAsync<Overview>(host.Client, "overview");
        Assert.Equal((0, 2), (overview.OldEnvironments.Count, overview.EnvironmentsOfUnknownAge));

        host.Time.Now = _fileTime.AddDays(30).AddSeconds(-1);
        Assert.False((await GetAsync<EnvironmentDetail>(host.Client, "environment?name=test")).Age.IsOld);
        host.Time.Now = _fileTime.AddDays(30);
        Assert.Equal(new DataAge(_fileTime, true), (await GetAsync<EnvironmentDetail>(host.Client, "environment?name=TEST")).Age);
        Assert.Equal(["test"], (await GetAsync<Overview>(host.Client, "overview")).OldEnvironments);

        // The old file again, one that is incomplete, and a try are no news
        await MarkAsync(host.Client, [Environment("test", null, (EnvironmentFile.Shop, "2.0"))]);
        await MarkAsync(host.Client, [WithTime(Environment("test", null, isComplete: false, (EnvironmentFile.Shop, "2.0")), host.Time.Now)]);
        await MarkAsync(host.Client, [WithTime(Environment("test", null, (EnvironmentFile.Shop, "2.0")), host.Time.Now)], isDryRun: true);
        Assert.Contains(("test", _fileTime, true), await GetAgesAsync());

        var newer = host.Time.Now;
        await MarkAsync(host.Client, [WithTime(Environment("test", null, (EnvironmentFile.Shop, "2.0")), newer)]);
        // The builds on the pages are still the ones from before
        Assert.Contains(("test", _fileTime, true), await GetAgesAsync(isNew: false));
        Assert.Contains(("test", newer, false), await GetAgesAsync());

        async Task<IEnumerable<(string, DateTimeOffset?, bool)>> GetAgesAsync(bool isNew = true)
        {
            // A reading is kept for a while
            host.Time.Now = host.Time.Now.AddMinutes(isNew ? 6 : 0);
            return (await GetAsync<IReadOnlyList<EnvironmentSummary>>(host.Client, "environments")).Select(x => (x.Name, x.Age.From, x.Age.IsOld));
        }
    }

    [Fact]
    public async Task AnOlderFileTakesNothingAway()
    {
        await using var host = await CommandHost.StartAsync();
        foreach (var version in new[] { "1.0", "2.0" })
        {
            host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, version);
        }

        var newer = _fileTime.AddMinutes(30);
        await MarkAsync(host.Client, [WithTime(Environment("test", null, (EnvironmentFile.Shop, "2.0")), newer)]);

        // Somebody runs the job from before again
        var result = await MarkAsync(host.Client, [Environment("test", null, (EnvironmentFile.Shop, "1.0"))]);

        Assert.Contains("older than the last one", result["problems"]!.ToJsonString(), StringComparison.Ordinal);
        host.Time.Now = host.Time.Now.AddMinutes(6);
        var environment = await GetAsync<EnvironmentDetail>(host.Client, "environment?name=test");
        Assert.Equal((2, newer), (host.Hub.Server.Projects.Count(x => x["tags"]!.ToJsonString().Contains("env:test", StringComparison.Ordinal)), environment.Age.From));
    }

    [Fact]
    public async Task AnEnvironmentBecomesOldWithItsCluster()
    {
        await using var host = await CommandHost.StartAsync();
        await MarkAsync(host.Client, [Environment("test", "cluster-a", (EnvironmentFile.Shop, "2.0")), Environment("cluster-a", null, (EnvironmentFile.Ingress, "1.0"))]);

        // Only its own file still comes
        host.Time.Now = _fileTime.AddDays(30);
        await MarkAsync(host.Client, [WithTime(Environment("test", "cluster-a", (EnvironmentFile.Shop, "2.0")), host.Time.Now)]);
        host.Time.Now = host.Time.Now.AddMinutes(6);

        Assert.Equal(new DataAge(_fileTime, true), (await GetAsync<EnvironmentDetail>(host.Client, "environment?name=test")).Age);
    }

    [Fact]
    public async Task TheTimeIsNotNewerThanTheBuildsWhenThePluginStopsAnswering()
    {
        await using var host = await CommandHost.StartAsync();
        host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0", tags: "env:test");
        Assert.Null(Assert.Single(await GetAsync<IReadOnlyList<EnvironmentSummary>>(host.Client, "environments")).Age.From);
        host.Time.Now = host.Time.Now.AddMinutes(1);
        await MarkAsync(host.Client, [Environment("test", null, (EnvironmentFile.Shop, "2.0"))]);

        host.Hub.Override = _ => FakeHub.Refuse(System.Net.HttpStatusCode.Forbidden);
        host.Time.Now = host.Time.Now.AddMinutes(6);
        Assert.Null(Assert.Single(await GetAsync<IReadOnlyList<EnvironmentSummary>>(host.Client, "environments")).Age.From);

        host.Hub.Override = _ => null;
        host.Time.Now = host.Time.Now.AddMinutes(6);
        Assert.Equal(_fileTime, Assert.Single(await GetAsync<IReadOnlyList<EnvironmentSummary>>(host.Client, "environments")).Age.From);
    }

    [Fact]
    public async Task ARemovedEnvironmentIsForgottenAlsoWhenABuildCannotBeChanged()
    {
        await using var host = await CommandHost.StartAsync();
        host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0");
        await MarkAsync(host.Client, [Environment("test", null, (EnvironmentFile.Shop, "2.0"))]);
        host.Hub.Override = x => x.Method == HttpMethod.Get ? null : FakeHub.Refuse(System.Net.HttpStatusCode.Forbidden);
        Assert.NotEmpty((await MarkAsync(host.Client, [Environment("other", null, (EnvironmentFile.Shop, "2.0"))], ["Test"]))["failures"]!.AsArray());
        host.Hub.Override = _ => null;

        // It comes back with a file that does not count
        await MarkAsync(host.Client, [Environment("test", null, isComplete: false, (EnvironmentFile.Shop, "2.0"))]);

        Assert.Null((await GetAsync<IReadOnlyList<EnvironmentSummary>>(host.Client, "environments")).Single(x => x.Name == "test").Age.From);
    }

    [Fact]
    public async Task AMarkingThatDidNotWorkMakesNothingLookNew()
    {
        await using var host = await CommandHost.StartAsync();
        host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0");
        host.Hub.AddBuild("CONTAINER", EnvironmentFile.Ingress, "1.0", tags: "env:test");
        host.Hub.Override = x => x.Method == HttpMethod.Get ? null : FakeHub.Refuse(System.Net.HttpStatusCode.Forbidden);

        var result = await MarkAsync(host.Client, [Environment("test", null, (EnvironmentFile.Shop, "2.0"))]);

        Assert.NotEmpty(result["failures"]!.AsArray());
        Assert.Null(Assert.Single(await GetAsync<IReadOnlyList<EnvironmentSummary>>(host.Client, "environments")).Age.From);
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
        Assert.Equal([("one", _fileTime), ("two", _fileTime)], await GetFilesAsync());

        // What an incomplete file does not list can still run. Without a file, nothing changes
        await RunAsync([Environment("one", null, (EnvironmentFile.Shop, "2.0"))]);
        await RunAsync([Environment("two", null, isComplete: false, (EnvironmentFile.Shop, "2.0"))]);
        Assert.Equal(["one 2.0", "two 1.0", "two 2.0"], await GetMissingAsync());

        // Not known to be removed before, although no build has its tag
        var result = await RunAsync([Environment("one", null, (EnvironmentFile.Shop, "2.0"))], "Two", "three");
        Assert.Equal(["three"], result["alreadyRemoved"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.Equal(["one 2.0"], await GetMissingAsync());
        Assert.Equal([("one", _fileTime)], await GetFilesAsync());

        // A newer file counts, and an older one after it does not
        var newer = _fileTime.AddMinutes(30);
        await RunAsync([WithTime(Environment("one", null, (EnvironmentFile.Shop, "2.0")), newer)]);
        await RunAsync([Environment("one", null, (EnvironmentFile.Shop, "1.0"))]);
        Assert.Equal(["one 1.0", "one 2.0"], await GetMissingAsync());
        Assert.Equal([("one", newer)], await GetFilesAsync());

        // The database does not take every character
        await RunAsync([Environment("one\0", null, (EnvironmentFile.Shop, "3.0\0"))]);
        Assert.Equal(["one 1.0", "one 2.0", "one? 3.0?"], await GetMissingAsync());
        Assert.Equal([("one", newer), ("one?", _fileTime)], await GetFilesAsync());

        // The file of the cluster comes only once
        await RunAsync([Environment("three", "cluster-a", (EnvironmentFile.Shop, "5.0")), Environment("cluster-a", null, (EnvironmentFile.Ingress, "1.0"))]);
        await RunAsync([WithTime(Environment("three", "cluster-a", (EnvironmentFile.Shop, "5.0")), newer)]);
        await GetMissingAsync();
        Assert.Contains(("three", _fileTime), await GetFilesAsync());

        // The same name for a page, and two for the database
        await RunAsync([Environment("\u03c3", null, (EnvironmentFile.Shop, "4.0"))]);
        await RunAsync([WithTime(Environment("\u03c2", null, (EnvironmentFile.Shop, "4.0")), newer)]);
        await GetMissingAsync();
        Assert.Contains(await GetFilesAsync(), x => x.Item2 == _fileTime && x.Item1 is "\u03c3" or "\u03c2");

        // The builds were changed, so the sender learns it
        await host.UseAsync(x => x.GetRequiredService<Storage.VardhallDbContext>().Database.ExecuteSqlRawAsync("ALTER TABLE environment_files ADD CONSTRAINT full_disk CHECK (false) NOT VALID", TestContext.Current.CancellationToken));
        result = await RunAsync([WithTime(Environment("one", null, (EnvironmentFile.Shop, "2.0")), newer.AddMinutes(1))]);
        Assert.Contains("the time of the files could not be kept", Assert.Single(result["failures"]!.AsArray())!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("one 2.0", await GetMissingAsync());
        Assert.Contains(("one", newer), await GetFilesAsync());

        async Task<IEnumerable<(string, DateTimeOffset?)>> GetFilesAsync() =>
            (await GetAsync<IReadOnlyList<EnvironmentSummary>>(host.Client, "environments", keys[KeyPurpose.Read])).Select(x => (x.Name, x.Age.From));
    }

    private static JsonObject WithTime(JsonObject environment, DateTimeOffset time)
    {
        environment["timestamp"] = time.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        return environment;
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
