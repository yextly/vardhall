using System.IO.Compression;
using System.Text;
using Google.Protobuf.WellKnownTypes;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Plugins.V1;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>When a plugin is asked, and when its last answer is enough.</summary>
public sealed class AnswerCacheTests
{
    private const string Quill = "pkg:nuget/Quill@1.0";

    [Fact]
    public async Task AValidAnswerIsUsedAfterARestart()
    {
        await using var host = await SignInHost.StartAsync();
        AddShop(host.Hub);
        await ReadAsync(host);
        var (readAt, asked) = (host.Time.Now, host.Hub.Paths.Count);
        Assert.NotEqual(0, asked);

        await host.RestartAsync();
        host.Time.Now += TimeSpan.FromMinutes(4);
        var snapshot = await ReadAsync(host);

        Assert.Equal(asked, host.Hub.Paths.Count);
        Assert.Equal(readAt, snapshot.ReadAt);
        Assert.Single(snapshot.Findings!);
        Assert.Empty(snapshot.Problems);

        await host.RestartAsync();
        host.Time.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(host.Time.Now, (await ReadAsync(host)).ReadAt);
        Assert.True(host.Hub.Paths.Count > asked);
    }

    [Fact]
    public async Task APluginThatIsDownAfterARestartStillHasItsLastAnswer()
    {
        await using var host = await SignInHost.StartAsync();
        AddShop(host.Hub);
        await ReadAsync(host);

        await host.StopPluginAsync();
        await host.RestartAsync();
        host.Time.Now += TimeSpan.FromHours(3);
        var snapshot = await ReadAsync(host);

        Assert.Single(snapshot.Findings!);
        Assert.Equal(new Problem("The builds and vulnerabilities are from 2026-01-01 12:00 UTC, because newer ones could not be read.", "Dependency-Track: Plugin container 1 cannot be reached."), Assert.Single(snapshot.Problems));
    }

    [Fact]
    public async Task TheComponentsOfABuildAreReadAgainOnlyForANewSbom()
    {
        await using var host = await SignInHost.StartAsync();
        var shop = AddShop(host.Hub);
        int CountAsked() => host.Hub.Paths.Count(x => x.StartsWith("/v1/component/project/", StringComparison.Ordinal));

        Assert.Single(await ReadComponentsAsync(host));
        await host.RestartAsync();
        host.Time.Now += TimeSpan.FromHours(3);
        Assert.Single(await ReadComponentsAsync(host));
        Assert.Equal(1, CountAsked());

        host.Hub.AddComponent(shop, "Ink", "2.0", "pkg:nuget/Ink@2.0");
        shop["lastBomImport"] = shop["lastBomImport"]!.GetValue<long>() + 1000;
        host.Time.Now += TimeSpan.FromHours(1);
        Assert.Equal(2, (await ReadComponentsAsync(host)).Count);
        Assert.Equal(2, CountAsked());
    }

    [Theory]
    [InlineData("\"Format\" = 0")]
    [InlineData("\"Content\" = 'damaged'")]
    [InlineData("\"Content\" = substring(\"Content\" from 1 for 20)")]
    public async Task AnAnswerThatThisVersionCannotReadIsAskedAgain(string change)
    {
        await using var host = await SignInHost.StartAsync();
        AddShop(host.Hub);
        await ReadAsync(host);
        var asked = host.Hub.Paths.Count;

        await host.Database.ReadAsync<int>($"WITH changed AS (UPDATE plugin_answers SET {change} RETURNING 1) SELECT count(*)::int FROM changed");
        await host.RestartAsync();
        var snapshot = await ReadAsync(host);

        Assert.True(host.Hub.Paths.Count > asked);
        Assert.Single(snapshot.Findings!);
        Assert.Empty(snapshot.Problems);
    }

    [Fact]
    public async Task WithoutTheTableThePluginsAreAsked()
    {
        await using var host = await SignInHost.StartAsync();
        AddShop(host.Hub);
        await host.Database.ReadAsync<int>("DO $$ BEGIN DROP TABLE plugin_answers; END $$; SELECT 1");

        var snapshot = await ReadAsync(host);

        Assert.Single(snapshot.Findings!);
        Assert.Empty(snapshot.Problems);
        Assert.Contains(host.Lines, x => x.Contains("could not be kept", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheKeysAndAddressesAreNotKept()
    {
        await using var second = new InventedPlugin();
        await second.StartAsync();
        second.Parts.Add(new FindingsPart { Problem = $"Bearer {SourcePlugin.Key} at {second.Address} failed" });
        await using var host = await SignInHost.StartAsync("--plugins", second.Address);
        await Assert.ThrowsAsync<PluginFailureException>(() => ReadAsync(host));

        Assert.Equal(2, await host.Database.ReadAsync<long>("SELECT count(*) FROM plugin_answers"));
        foreach (var question in new[] { "plugins", "findings" })
        {
            var text = await host.Database.ReadAsync<string>($"SELECT \"Source\" || \"Plugin\" || \"Question\" FROM plugin_answers WHERE \"Question\" = '{question}'")
                + Unpack(await host.Database.ReadAsync<byte[]>($"SELECT \"Content\" FROM plugin_answers WHERE \"Question\" = '{question}'"));

            Assert.Contains("invented", text, StringComparison.Ordinal);
            Assert.DoesNotContain(SourcePlugin.Key, text, StringComparison.Ordinal);
            Assert.DoesNotContain(new Uri(second.Address).Authority, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AnAnswerThatNobodyNeedsAnyMoreIsDeleted()
    {
        await using var host = await SignInHost.StartAsync();
        AddShop(host.Hub);
        await ReadAsync(host);

        host.Time.Now += DatabaseAnswerStore.UnusedLimit;
        await host.Services.GetRequiredService<Maintenance>().RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.NotEqual(0, await host.Database.ReadAsync<long>("SELECT count(*) FROM plugin_answers"));

        host.Time.Now += TimeSpan.FromMinutes(6);
        await host.Services.GetRequiredService<Maintenance>().RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, await host.Database.ReadAsync<long>("SELECT count(*) FROM plugin_answers"));
    }

    [Fact]
    public async Task ThePluginSaysHowLongItIsNotAsked()
    {
        await using var second = new InventedPlugin();
        await second.StartAsync();
        await using var host = await TestHost.StartWithAsync([second.Address]);
        second.AddBuild(FakeHub.GetId(AddShop(host.Hub, isAffected: false)));
        second.Parts.Add(new FindingsPart { Validity = new Validity { ValidFor = TimeSpan.FromDays(1).ToDuration() } });
        await host.GetAsync<Overview>("overview");

        // It would fail now, but nobody asks
        second.FailsAfter = 0;
        host.Time.Now += TimeSpan.FromHours(23);
        Assert.Empty((await host.GetAsync<Overview>("overview")).Problems);
        Assert.Equal(1, second.Requests);

        host.Time.Now += TimeSpan.FromHours(1);
        Assert.Contains("The vulnerabilities of one source are from 2026-01-01 12:00 UTC", Assert.Single((await host.GetAsync<Overview>("overview")).Problems), StringComparison.Ordinal);
        Assert.Equal(2, second.Requests);
    }

    /// <summary>The kept answer is about the old SBOM.</summary>
    [Fact]
    public async Task ANewSbomIsNotCleanBecauseTheOldOneWas()
    {
        await using var second = new InventedPlugin();
        await second.StartAsync();
        await using var host = await TestHost.StartWithAsync([second.Address]);
        var shop = AddShop(host.Hub, isAffected: false);
        second.AddBuild(FakeHub.GetId(shop), knowsUnchecked: true);
        second.Parts.Add(new FindingsPart { Validity = new Validity { ValidFor = TimeSpan.FromDays(1).ToDuration() } });
        Assert.Equal(0, (await host.GetAsync<Overview>("overview")).Content.FindingsInUse);

        host.Time.Now += TimeSpan.FromHours(1);
        shop["lastBomImport"] = host.Time.Now.ToUnixTimeMilliseconds();
        host.Time.Now += TimeSpan.FromHours(1);
        var unknown = (await host.GetAsync<Overview>("overview")).Content;
        Assert.Null(unknown.FindingsInUse);
        Assert.Null(unknown.UrgentInUse);
        Assert.Null(unknown.WithoutLikelihoodInUse);

        host.Time.Now += TimeSpan.FromHours(22);
        Assert.Equal(0, (await host.GetAsync<Overview>("overview")).Content.FindingsInUse);
    }

    [Fact]
    public async Task AnotherVersionOfTheContractIsSaidAlsoWhileTheAnswerIsValid()
    {
        await using var second = new InventedPlugin();
        await second.StartAsync();
        await using var host = await TestHost.StartWithAsync([second.Address]);
        second.AddBuild(FakeHub.GetId(AddShop(host.Hub, isAffected: false)));
        second.Parts.Add(new FindingsPart { Validity = new Validity { ValidFor = TimeSpan.FromDays(1).ToDuration() } });
        await host.GetAsync<Overview>("overview");

        second.Description.ContractVersion++;
        host.Time.Now += HubReader.Lifetime;

        Assert.Contains("version 2 of the contract", Assert.Single((await host.GetAsync<Overview>("overview")).Details), StringComparison.Ordinal);
        Assert.Equal(1, second.Requests);
    }

    [Fact]
    public async Task WhatWasMissingIsStillSaidWhenThePluginFails()
    {
        await using var second = new InventedPlugin();
        await second.StartAsync();
        await using var host = await TestHost.StartWithAsync([second.Address]);
        AddShop(host.Hub);
        second.Parts.Add(new FindingsPart { Problem = "Half of the packages were not looked at." });
        await host.GetAsync<Overview>("overview");

        second.FailsAfter = 0;
        host.Time.Now += HubReader.Lifetime;

        Assert.Contains((await host.GetAsync<Overview>("overview")).Details, x => x.EndsWith(": Half of the packages were not looked at.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnAnswerFromAWrongClockIsAskedAgainAndReplaced()
    {
        await using var host = await SignInHost.StartAsync();
        AddShop(host.Hub);
        var now = host.Time.Now;
        host.Time.Now += TimeSpan.FromDays(365);
        await ReadAsync(host);
        var asked = host.Hub.Paths.Count;

        host.Time.Now = now;
        await host.RestartAsync();
        Assert.Equal(now, (await ReadAsync(host)).ReadAt);
        Assert.True(host.Hub.Paths.Count > asked);

        asked = host.Hub.Paths.Count;
        await host.RestartAsync();
        Assert.Equal(now, (await ReadAsync(host)).ReadAt);
        Assert.Equal(asked, host.Hub.Paths.Count);
    }

    [Fact]
    public async Task ASlowerCopyDoesNotReplaceANewerAnswer()
    {
        await using var host = await SignInHost.StartAsync();
        var store = host.Services.GetRequiredService<IAnswerStore>();
        var key = new AnswerKey("source", "plugin", "question");
        var now = host.Time.Now;
        Task SaveAsync(byte content, DateTimeOffset confirmedAt, bool replacesNewer = false) => store.SaveAsync(key, new StoredAnswer(confirmedAt, now.AddHours(1), [content]), now, replacesNewer, TestContext.Current.CancellationToken);
        async Task<byte> FindAsync() => Assert.Single((await store.FindAsync(key, TestContext.Current.CancellationToken))!.Content);

        await SaveAsync(1, now);
        await SaveAsync(2, now.AddHours(-3));
        Assert.Equal(1, await FindAsync());

        await SaveAsync(3, now);
        Assert.Equal(3, await FindAsync());

        await SaveAsync(4, now.AddHours(-3), replacesNewer: true);
        Assert.Equal(4, await FindAsync());
    }

    [Fact]
    public async Task TheAccountsAreLookedAfterAlsoWithoutTheKeptAnswers()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        await host.AddAsync(administrator, "reader", Role.Viewer);
        await host.Database.ReadAsync<int>("DO $$ BEGIN DROP TABLE plugin_answers; END $$; SELECT 1");

        host.Time.Now += Maintenance.UnusedLimit + TimeSpan.FromDays(1);
        await Assert.ThrowsAnyAsync<Exception>(() => host.Services.GetRequiredService<Maintenance>().RunOnceAsync(TestContext.Current.CancellationToken));

        Assert.Equal(1, await host.Database.ReadAsync<long>("SELECT count(*) FROM accounts WHERE \"IsBlocked\""));
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 1)]
    [InlineData(29, 0)]
    [InlineData(3000, 1)]
    public async Task AValidityHasLimits(int days, int askedAgainAfterAMonth)
    {
        await using var second = new InventedPlugin();
        await second.StartAsync();
        second.Parts.Add(new FindingsPart { Validity = new Validity { ValidFor = TimeSpan.FromDays(days).ToDuration(), ConfirmedAt = DateTimeOffset.UtcNow.AddYears(5).ToTimestamp() } });
        await using var host = await TestHost.StartWithAsync([second.Address]);
        await host.GetAsync<Overview>("overview");

        // A clock that is ahead must not make old data look new
        var status = (await host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content.Single(x => x.Name == "Invented scanner");
        Assert.Equal(host.Time.Now, status.AnsweredAt);

        host.Time.Now += days == 29 ? TimeSpan.FromDays(28) : AnswerCache.MaximumValidity;
        await host.GetAsync<Overview>("overview");
        Assert.Equal(1 + askedAgainAfterAMonth, second.Requests);
    }

    [Fact]
    public async Task WhoOpensTheSameBuildAtTheSameTimeWaitsForOneAnswer()
    {
        await using var host = await TestHost.StartAsync();
        var shop = FakeHub.GetId(AddShop(host.Hub));
        await host.GetAsync<Overview>("overview");
        var gate = new TaskCompletionSource();
        host.Hub.Gate = gate.Task;

        var requests = Enumerable.Range(0, 10).Select(x => host.GetAsync<BuildDetail>($"builds/{shop}")).ToList();
        await Task.Delay(200, TestContext.Current.CancellationToken);
        gate.SetResult();

        Assert.All(await Task.WhenAll(requests), x => Assert.Single(x.Content.Components));
        Assert.Single(host.Hub.Paths, x => x.StartsWith("/v1/component/project/", StringComparison.Ordinal));
    }

    private static System.Text.Json.Nodes.JsonObject AddShop(FakeHub hub, bool isAffected = true)
    {
        var shop = hub.AddBuild("CONTAINER", "registry.example.com/shop", "1.0", latest: true, tags: "env:test");
        var component = hub.AddComponent(shop, "Quill", "1.0", Quill);
        if (isAffected)
        {
            hub.AddFinding(shop, component, "CVE-2026-1");
        }

        return shop;
    }

    private static Task<Snapshot> ReadAsync(SignInHost host) => host.Services.GetRequiredService<HubReader>().GetAsync(TestContext.Current.CancellationToken);

    private static async Task<IReadOnlyList<Collector.DependencyTrack.BuildComponent>> ReadComponentsAsync(SignInHost host)
    {
        var snapshot = await ReadAsync(host);
        return await host.Services.GetRequiredService<HubReader>().GetComponentsAsync(snapshot, snapshot.Projects.Single(), TestContext.Current.CancellationToken);
    }

    private static string Unpack(byte[] content)
    {
        using var reader = new StreamReader(new BrotliStream(new MemoryStream(content), CompressionMode.Decompress), Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
