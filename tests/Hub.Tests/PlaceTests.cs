using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Tests;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;
using EnvironmentFile = Yextly.Vardhall.Collector.Tests.EnvironmentFile;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What the database keeps about the environments and clusters.</summary>
public sealed class PlaceTests : IAsyncLifetime
{
    private const string Shop = $"containers/{EnvironmentFile.Shop}/2.0";
    private const string Ingress = $"containers/{EnvironmentFile.Ingress}/1.0";

    private readonly Dictionary<KeyPurpose, string> _keys = [];
    private SignInHost _host = null!;
    private Visitor _administrator = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await SignInHost.StartAsync();
        (_administrator, _) = await _host.SignInFirstAsync();
        foreach (var purpose in new[] { KeyPurpose.Mark, KeyPurpose.Read })
        {
            _keys[purpose] = (await _administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest($"tests {purpose}", purpose, new DateOnly(2026, 6, 1)))).Key;
        }
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task WhatTheVersionBeforeFoundIsTakenOverOnce()
    {
        var shop = _host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0", tags: ["env:contoso/test", "env:alone"]);
        var from = _host.Time.Now.AddDays(-3);
        await _host.UseAsync(async x =>
        {
            var database = x.GetRequiredService<VardhallDbContext>();
            database.RunningContainers.Add(new RunningContainer { Id = Guid.CreateVersion7(), Environment = "contoso/test", Name = EnvironmentFile.Ingress, Version = "1.0" });
            database.EnvironmentFiles.Add(new Storage.EnvironmentFile { Environment = "contoso/test", Timestamp = from, DataFrom = from, SavedAt = from });
            await database.SaveChangesAsync(Token).ConfigureAwait(false);
        });
        var before = await ShowAsync();
        Assert.Equal((from, (DateTimeOffset?)null), await GetAgesAsync());

        // Two at the same moment, as after a start
        await Task.WhenAll(RunWorkerAsync(), LinkAsync("environments/other", Ingress));

        Assert.Equal([.. before, "environments/other", $"  {Ingress}"], await ShowAsync());
        Assert.Equal((from, (DateTimeOffset?)null), await GetAgesAsync());
        Assert.True(shop["active"]!.GetValue<bool>());
        Assert.Equal(["env:contoso/test", "env:alone"], FakeDependencyTrack.GetTags(shop));

        // Nothing reads the tags after that
        shop["tags"] = new System.Text.Json.Nodes.JsonArray();
        await _host.RestartAsync();
        Assert.Equal([.. before, "environments/other", $"  {Ingress}"], await ShowAsync());
        Assert.Equal(1, await _host.Database.ReadAsync<long>("SELECT count(*) FROM audit_entries WHERE \"Action\" LIKE 'Took over%'"));

        async Task<(DateTimeOffset?, DateTimeOffset?)> GetAgesAsync()
        {
            var environments = await GetAsync<IReadOnlyList<EnvironmentSummary>>("environments");
            return (environments.Single(x => x.Name == "contoso/test").Age.From, environments.Single(x => x.Name == "alone").Age.From);
        }
    }

    [Fact]
    public async Task CallsAtTheSameMomentAllCount()
    {
        await Task.WhenAll(
        [
            .. Enumerable.Range(0, 6).Select(x => LinkAsync($"environments/{x}", "clusters/shared", "bundles/suite/1")),
            .. Enumerable.Range(0, 6).Select(x => LinkAsync("environments/Same", $"containers/registry.example.com/{x}/1", "bundles/suite/1")),
            LinkAsync("clusters/shared", Ingress),
        ]);

        var places = await GetPlacesAsync();
        Assert.Equal(["0", "1", "2", "3", "4", "5", "same", "shared"], places.Select(x => x.Name).Order(StringComparer.Ordinal));
        Assert.Equal(7, places.Single(x => x.Name == "same").Links.Count);
        Assert.All(places.Where(x => x.Name.Length == 1), x => Assert.Equal(["bundles/suite/1", "clusters/shared"], x.Links.Select(l => l.Target.Path).Order(StringComparer.Ordinal)));
    }

    [Fact]
    public async Task ACallWaitsOnlyForTheSameEnvironment()
    {
        await LinkAsync("environments/one", Shop);
        await _host.UseAsync(async x =>
        {
            var database = x.GetRequiredService<VardhallDbContext>();
            await using var transaction = await database.Database.BeginTransactionAsync(Token);
            await database.LockPlacesAsync(["one"], Token);

            await LinkAsync("environments/two", Shop).WaitAsync(TimeSpan.FromSeconds(20), Token);
            var waiting = LinkAsync("environments/one", Ingress);
            await _host.Database.WaitForLocksAsync(1);
            Assert.False(waiting.IsCompleted);
            await transaction.RollbackAsync(Token);
            await waiting;
        });

        Assert.Equal(2, (await GetPlacesAsync()).Single(x => x.Name == "one").Links.Count);
    }

    [Fact]
    public async Task EveryPartOfALinkComesBackAfterARestart()
    {
        await LinkAsync("environments/Contoso/Test", "clusters/Cluster-1", "bundles/Contoso-Suite/7.0", Shop, "applications/chart/1");
        await LinkAsync("environments/contoso/test", "bundles/contoso-suite/7.1");
        await UnlinkAsync("environments/contoso/test", "applications/chart/1");
        var before = Assert.Single(await GetPlacesAsync());

        await _host.RestartAsync();

        var after = Assert.Single(await GetPlacesAsync());
        Assert.Equal(before.Links.OrderBy(x => x.Target.Path), after.Links.OrderBy(x => x.Target.Path));
        Assert.Equal((before with { Links = [] }).Path, (after with { Links = [] }).Path);
        Assert.Equal(["bundles/contoso-suite/7.1", "clusters/Cluster-1", Shop], after.Links.Select(x => x.Target.Path).Order(StringComparer.Ordinal));
        Assert.All(after.Links, x => Assert.Equal((_host.Time.Now, _host.Time.Now.AddDays(30), "Key tests Mark"), (x.DataFrom, x.EndsAt, x.RenewedBy)));

        await UnlinkAsync("environments/contoso/test", "bundles/contoso-suite/7.1", "clusters/cluster-1", Shop);
        Assert.Empty(await GetPlacesAsync());
        Assert.Equal(0, await _host.Database.ReadAsync<long>("SELECT count(*) FROM links"));
    }

    [Fact]
    public async Task TheAuditLogSaysWhatChanged()
    {
        await LinkAsync("environments/test", "bundles/suite/1");
        await LinkAsync("environments/test", "bundles/suite/1");
        await LinkAsync("environments/Test", "bundles/suite/2");

        var lines = (await _administrator.GetAsync<AuditPage>("GET", "api/audit")).Lines.Where(x => x.Action == "Changed what runs").OrderBy(x => x.After, StringComparer.Ordinal);

        Assert.Equal([("environments/test", null, "bundles/suite/1"), ("environments/test", "bundles/suite/1", "bundles/suite/2")], lines.Select(x => (x.Subject, x.Before, x.After)));
    }

    [Fact]
    public async Task AnEnvironmentIsAsOldAsItsOldestReport()
    {
        var first = _host.Time.Now;
        await LinkAsync("environments/test", "clusters/cluster-1", Shop);
        await LinkAsync("clusters/cluster-1", Ingress);

        // Only the environment still reports
        _host.Time.Now = first.AddDays(30);
        await LinkAsync("environments/test", "clusters/cluster-1", Shop);
        Assert.Equal(new DataAge(first, true), await GetAgeAsync());
        Assert.Equal(["cluster-1", "test"], (await GetAsync<Overview>("overview")).OldEnvironments.Order(StringComparer.Ordinal));

        await LinkAsync("clusters/cluster-1", Ingress);
        Assert.Equal(new DataAge(first.AddDays(30), false), await GetAgeAsync());
        Assert.Empty((await GetAsync<Overview>("overview")).OldEnvironments);

        async Task<DataAge> GetAgeAsync() => (await GetAsync<EnvironmentDetail>("environment?name=TEST")).Age;
    }

    [Fact]
    public async Task WithoutTheDatabaseNothingIsSavedAndThePagesUseTheTags()
    {
        _host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0");
        await LinkAsync("environments/test", Shop, Ingress);
        await RunWorkerAsync();
        await _host.Database.ReadAsync<int>("ALTER TABLE places RENAME TO places_away; SELECT 1");

        var failure = await Assert.ThrowsAsync<HubException>(() => LinkAsync("environments/test", "bundles/suite/1"));
        Assert.DoesNotContain("places", failure.Message, StringComparison.Ordinal);
        _host.Time.Now = _host.Time.Now.AddMinutes(6);
        var answer = await ConnectAsync<IReadOnlyList<EnvironmentSummary>>("environments");
        Assert.Equal(("test", 1), (Assert.Single(answer.Content).Name, answer.Content[0].Containers));
        Assert.Contains(answer.Problems, x => x.Contains("from the tags in Dependency-Track", StringComparison.Ordinal));
        await Assert.ThrowsAnyAsync<Exception>(RunWorkerAsync);

        await _host.Database.ReadAsync<int>("ALTER TABLE places_away RENAME TO places; SELECT 1");
        Assert.Equal(2, Assert.Single(await GetPlacesAsync()).Links.Count);
    }

    [Fact]
    public async Task WithoutABuildNothingIsTakenOver()
    {
        await _host.UseAsync(async x =>
        {
            var database = x.GetRequiredService<VardhallDbContext>();
            database.EnvironmentFiles.Add(new Storage.EnvironmentFile { Environment = "contoso/test", Timestamp = _host.Time.Now, DataFrom = _host.Time.Now, SavedAt = _host.Time.Now });
            await database.SaveChangesAsync(Token).ConfigureAwait(false);
        });

        Assert.Contains("shows no build at all", (await Assert.ThrowsAsync<HubException>(() => Connect(KeyPurpose.Mark).LinkAsync(new LinkRequest { Place = "environments/test", Paths = [Shop], IsDryRun = true }, isLinking: true, Token))).Message, StringComparison.Ordinal);
        Assert.Contains("shows no build at all", (await Assert.ThrowsAsync<HubException>(() => LinkAsync("environments/test", Shop))).Message, StringComparison.Ordinal);

        _host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0", tags: "env:contoso/test");
        await RunWorkerAsync();
        Assert.Equal("contoso/test", Assert.Single(await GetPlacesAsync()).Name);
    }

    [Fact]
    public async Task NoUploadIsPassedOnWhileABuildChanges()
    {
        await _host.UseAsync(async x =>
        {
            var uploads = x.GetRequiredService<Commands.SbomReceiver>();
            using (await uploads.WaitForUploadsAsync(Token))
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => uploads.WaitForUploadsAsync(limit.Token));
            }

            // One that gave up keeps nothing
            (await uploads.WaitForUploadsAsync(Token).WaitAsync(TimeSpan.FromSeconds(10), Token)).Dispose();
        });
    }

    /// <summary>These two are the same for .NET when it ignores the case, and two for the database.</summary>
    [Fact]
    public async Task NoNameBreaksThePages()
    {
        await LinkAsync("environments/\u03c3", Shop);
        await LinkAsync("environments/\u03c2", Ingress);
        await LinkAsync($"environments/\ud83d\ude00{new string('b', 249)}", Shop);

        Assert.Equal((await GetPlacesAsync()).Count, (await GetAsync<IReadOnlyList<EnvironmentSummary>>("environments")).Count);
        await RunWorkerAsync();
        Assert.Equal(EnvironmentFile.Shop, Assert.Single((await GetAsync<EnvironmentDetail>("environment?name=%CF%83")).Missing).Build.Name);
        Assert.Equal(EnvironmentFile.Ingress, Assert.Single((await GetAsync<EnvironmentDetail>("environment?name=%CF%82")).Missing).Build.Name);
        Assert.Equal([$"  {Shop}", $"  {Ingress}"], (await ShowAsync()).Where((x, i) => (i > 0) && x.StartsWith(' ')).Distinct().OrderDescending(StringComparer.Ordinal));
    }

    private VardhallClient Connect(KeyPurpose purpose) => new(_host.Client, _host.Client.BaseAddress!, _keys[purpose]);

    private Task<LinkResult> LinkAsync(string place, params string[] paths) => Connect(KeyPurpose.Mark).LinkAsync(new LinkRequest { Place = place, Paths = paths }, isLinking: true, Token);

    private Task<LinkResult> UnlinkAsync(string place, params string[] paths) => Connect(KeyPurpose.Mark).LinkAsync(new LinkRequest { Place = place, Paths = paths }, isLinking: false, Token);

    private async Task<IReadOnlyList<Place>> GetPlacesAsync()
    {
        IReadOnlyList<Place>? places = null;
        await _host.UseAsync(async x => places = await x.GetRequiredService<IPlaceStore>().GetAsync(Token));
        return places!;
    }

    private Task RunWorkerAsync() => _host.UseAsync(x => x.GetRequiredService<LinkWorker>().RunOnceAsync(Token));

    // Each environment, and what is directly in it
    private async Task<IReadOnlyList<string>> ShowAsync()
    {
        var lines = new List<string>();
        foreach (var item in (await Connect(KeyPurpose.Read).ListAsync(ItemPath.Parse("environments/"), false, Token)).Items.OrderBy(x => x.Path == "environments/other"))
        {
            lines.Add(item.Path);
            lines.AddRange((await Connect(KeyPurpose.Read).ListAsync(ItemPath.Parse(item.Path), false, Token)).Items.Single().Items.Select(x => $"  {x.Path}"));
        }

        return lines;
    }

    private async Task<T> GetAsync<T>(string address)
    {
        // A reading is kept for a while
        _host.Time.Now = _host.Time.Now.AddMinutes(6);
        return (await ConnectAsync<T>(address)).Content;
    }

    // With a key, because a session ends sooner
    private async Task<Answer<T>> ConnectAsync<T>(string address)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/{address}");
        request.Headers.Authorization = new("Bearer", _keys[KeyPurpose.Read]);
        using var response = await _host.Client.SendAsync(request, Token);
        var type = (System.Text.Json.Serialization.Metadata.JsonTypeInfo<Answer<T>>)ApiJsonContext.Default.GetTypeInfo(typeof(Answer<T>))!;
        return System.Text.Json.JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(Token), type)!;
    }
}
