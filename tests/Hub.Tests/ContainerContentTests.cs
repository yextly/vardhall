using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Tests;
using Yextly.Vardhall.Collector.Uploads;
using Yextly.Vardhall.Collector.Vulnerabilities;
using Yextly.Vardhall.Hub.Commands;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;
using EnvironmentFile = Yextly.Vardhall.Collector.Tests.EnvironmentFile;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>A container whose upload says which applications are inside.</summary>
public sealed class ContainerContentTests : IAsyncLifetime
{
    private const string Shop = "registry.example.com/web/shop";
    private const string Cart = "applications/shop-cart/3.1.0";
    private const string Reports = "applications/shop-reports/2.0.0";
    private const string ShopPath = "containers/registry.example.com/web/shop/1.4.0";

    private readonly TemporaryFolder _folder = new();
    private readonly StringWriter _output = new() { NewLine = "\n" };
    private readonly StringWriter _error = new() { NewLine = "\n" };
    private CommandHost _host = null!;

    private FakeHub Hub => _host.Hub;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _host = await CommandHost.StartAsync();

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _output.Dispose();
        _error.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public async Task AContainerIsCompleteWithoutABundle()
    {
        var cluster = Hub.AddBuild("PLATFORM", "cluster-1", "1.33.4", true);
        cluster["purl"] = "pkg:k8s/k8s.io%2Fkubernetes@1.33.4";
        Hub.AddBuild("CONTAINER", Shop, "1.4.0");
        var cart = Hub.AddBuild("APPLICATION", "shop-cart", "3.1.0");
        Hub.AddFinding(cart, Hub.AddComponent(cart, "Quill", "1.0", "pkg:nuget/Quill@1.0"), "CVE-2026-1");
        Hub.Vulnerabilities["NVD/CVE-2026-1"] = ([], [cart]);
        await UploadAsync(contains: [Cart, Reports]);
        await LinkAsync("cluster-1");

        const string Expected = $"clusters/cluster-1\n  {ShopPath}\n    {Cart}\n    {Reports}  (no SBOM)\n";
        Assert.Equal(Expected, await ShowAsync("clusters/cluster-1"));
        Assert.Equal($"{Cart}\n  {ShopPath}\n    clusters/cluster-1\n", await ShowAsync(Cart, holders: true));
        Assert.Contains("env:cluster-1", FakeDependencyTrack.GetTags(cart));

        // An upload that says nothing changes nothing
        await UploadAsync();
        Assert.Equal(Expected, await ShowAsync("clusters/cluster-1"));

        // The pages and the search know it too
        var application = await GetAsync<BuildDetail>($"builds/{cart["uuid"]}");
        Assert.Equal(["cluster-1"], application.Environments);
        Assert.Equal([Shop], application.Related.Select(x => x.Name));
        var environment = await GetAsync<EnvironmentDetail>("environment?name=cluster-1");
        Assert.Equal(["shop-cart"], environment.Applications.Select(x => x.Build.Name));
        Assert.Equal(["shop-reports"], environment.Missing.Select(x => x.Build.Name));
        Assert.Equal(Shop, environment.Missing[0].Containers.Single().Name);

        _output.GetStringBuilder().Clear();
        Assert.Equal(AffectedCommand.Done, await AffectedCommand.RunAsync(_host.CreateClient(), "CVE-2026-1", _output, _error, Token));
        Assert.Contains("shop-cart:3.1.0: cluster-1", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheLastListCountsAndOneContainerDoesNotChangeAnother()
    {
        Hub.AddBuild("CONTAINER", Shop, "1.4.0");
        Hub.AddBuild("CONTAINER", Shop, "1.5.0");
        Hub.AddBuild("CONTAINER", Shop, "1.6.0");
        await UploadAsync(contains: [Cart, Reports]);
        await UploadAsync(version: "1.5.0", contains: [Reports]);
        await UploadAsync(contains: ["applications/shop-cart/3.2.0"]);

        Assert.Equal($"{ShopPath}\n  applications/shop-cart/3.2.0  (no SBOM)\n", await ShowAsync(ShopPath));
        Assert.Equal($"containers/{Shop}/1.5.0\n  {Reports}  (no SBOM)\n", await ShowAsync($"containers/{Shop}/1.5.0"));
        // Somebody forgot it, because the others have it
        Assert.Equal($"containers/{Shop}/1.6.0  (applications not known)\n", await ShowAsync($"containers/{Shop}/1.6.0"));
    }

    [Fact]
    public async Task TheContainerCountsBeforeTheBundleAndTheDifferenceIsNamed()
    {
        Hub.AddBuild("CONTAINER", Shop, "1.4.0");
        Hub.AddBuild("CONTAINER", "registry.example.com/ingress", "4.2.0");
        Hub.AddBuild("APPLICATION", "shop-cart", "3.1.0");
        Hub.Server.AddBundle("contoso-suite", "7.1", (Shop, "1.4.0", [("shop-cart", "3.0.0")]), ("registry.example.com/ingress", "4.2.0", [("proxy", "1.0")]));
        Hub.Server.AddBundle("contoso-suite", "6.0", (Shop, "1.4.0", [("shop-cart", "2.0.0")]))["active"] = false;
        // It only groups containers, so nothing is different
        Hub.Server.AddBundle("fabrikam-suite", "1.0", (Shop, "1.4.0", []));

        await UploadAsync(contains: [Cart]);

        Assert.Equal(
            [$"{ShopPath} and bundles/contoso-suite/7.1 name different applications, and the container counts. Only the container has {Cart}. Only the bundle has applications/shop-cart/3.0.0."],
            _output.ToString().Split('\n').Skip(2).SkipLast(1));
        Assert.Equal(
            $"bundles/contoso-suite/7.1\n  containers/registry.example.com/ingress/4.2.0\n    applications/proxy/1.0  (no SBOM)\n  {ShopPath}\n    {Cart}\n",
            await ShowAsync("bundles/contoso-suite/7.1"));
        Assert.Equal($"fabrikam-suite/1.0 {ShopPath} {Cart}", $"fabrikam-suite/1.0 {string.Join(' ', (await ShowAsync("bundles/fabrikam-suite/1.0")).Split('\n').Skip(1).SkipLast(1).Select(x => x.Trim()))}");
        // What only the bundle names is not inside
        Assert.DoesNotContain((await GetAsync<Overview>("overview")).Missing, x => x.Build.Version == "3.0.0");

        // The bundle says it when it comes later. The case of a name does not count
        _output.GetStringBuilder().Clear();
        await UploadBundleAsync(("Shop-Cart", "3.1.0"));
        Assert.Equal(2, _output.ToString().Split('\n').SkipLast(1).Count());
        _output.GetStringBuilder().Clear();
        await UploadBundleAsync(("shop-cart", "3.1.0"), ("shop-reports", "2.0.0"));
        Assert.Equal(
            [$"{ShopPath} and bundles/contoso-suite/8.0 name different applications, and the container counts. Only the bundle has {Reports}."],
            _output.ToString().Split('\n').Skip(2).SkipLast(1));
    }

    [Fact]
    public async Task WhatWasNotAcceptedIsNotKept()
    {
        Hub.AddBuild("CONTAINER", Shop, "1.4.0");
        Hub.Override = x => x.RequestUri!.AbsolutePath.EndsWith("/v1/bom", StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.BadRequest, "The schema is wrong") : null;
        Assert.Equal(UploadCommand.Failed, await RunUploadAsync(Sbom("container"), Shop, "1.4.0", [Cart]));

        Hub.Override = _ => null;
        Assert.Equal($"{ShopPath}\n", await ShowAsync(ShopPath));
    }

    [Fact]
    public async Task TheUploadIsDoneAlsoWhenTheBundlesCannotBeRead()
    {
        Hub.AddBuild("CONTAINER", Shop, "1.4.0");
        var isUploaded = false;
        Hub.Override = x =>
        {
            isUploaded |= x.RequestUri!.AbsolutePath.EndsWith("/v1/bom", StringComparison.Ordinal);
            return isUploaded && (x.RequestUri.AbsolutePath == "/api/v1/project") ? FakeHub.Refuse(HttpStatusCode.InternalServerError) : null;
        };

        await UploadAsync(contains: [Cart]);

        Assert.Contains("Whether a bundle says something different about the applications is not known.", _output.ToString(), StringComparison.Ordinal);
        Hub.Override = _ => null;
        Assert.Equal($"{ShopPath}\n  {Cart}  (no SBOM)\n", await ShowAsync(ShopPath));
    }

    [Fact]
    public async Task AContainerThatIsGoneShowsNothing()
    {
        var shop = Hub.AddBuild("CONTAINER", Shop, "1.4.0");
        await UploadAsync(contains: [Cart]);
        Hub.Server.Projects.Remove(shop);

        Assert.Equal(ListCommand.Failed, await ListCommand.RunAsync(_host.CreateClient(), ShopPath, false, _output, _error, Token));
        Assert.Equal(ListCommand.Failed, await ListCommand.RunAsync(_host.CreateClient(), Cart, false, _output, _error, Token));

        // The application is in no known container now, and another version of the container is not blamed for the list
        var cart = Hub.AddBuild("APPLICATION", "shop-cart", "3.1.0");
        Hub.AddFinding(cart, Hub.AddComponent(cart, "Quill", "1.0", "pkg:nuget/Quill@1.0"), "CVE-2026-1");
        Hub.Vulnerabilities["NVD/CVE-2026-1"] = ([], [cart]);
        Hub.AddBuild("CONTAINER", Shop, "1.5.0");
        Assert.Equal($"containers/{Shop}/1.5.0\n", await ShowAsync($"containers/{Shop}/1.5.0"));
        _output.GetStringBuilder().Clear();
        await AffectedCommand.RunAsync(_host.CreateClient(), "CVE-2026-1", _output, _error, Token);
        Assert.Contains("in no known container", _output.ToString(), StringComparison.Ordinal);

        // The same tag has the same content when it comes back
        Hub.AddBuild("CONTAINER", Shop, "1.4.0");
        Assert.Equal($"{ShopPath}\n  {Cart}\n", await ShowAsync(ShopPath));
    }

    [Fact]
    public async Task TheBundlesAreNotAwaitedForLong()
    {
        Hub.AddBuild("CONTAINER", Shop, "1.4.0");
        _host.Services.GetRequiredService<SbomReceiver>().MaximumComparing = TimeSpan.Zero;

        await UploadAsync(contains: [Cart]);

        Assert.Contains("Reading the bundles takes too long.", _output.ToString(), StringComparison.Ordinal);
        Assert.Equal($"{ShopPath}\n  {Cart}  (no SBOM)\n", await ShowAsync(ShopPath));
    }

    [Fact]
    public async Task ADatabaseThatFailsDoesNotHideAnAcceptedSbom()
    {
        await using var host = await CommandHost.StartWithAsync(x => x.AddSingleton<IContainerContents, BrokenContents>());
        var client = host.CreateClient();
        SbomUpload Create(string content, string name, params string[] contains) => SbomUpload.Create(Encoding.UTF8.GetBytes(content), name, "1.4.0", false, null, contains);

        var failure = await Assert.ThrowsAsync<HubException>(() => client.UploadAsync(Create(Sbom("container"), Shop, Cart), Token));
        Assert.Contains("The SBOM was accepted, but the applications inside could not be kept", failure.Message, StringComparison.Ordinal);

        // A bundle keeps nothing here, so only the comparison is missing
        var receipt = await client.UploadAsync(Create(Bundle(("shop-cart", "3.1.0")), "contoso-suite"), Token);
        Assert.Contains("is not known. The database of Vardhall did not answer.", Assert.Single(receipt.Notes), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("contains=applications%2Fshop-cart", "has no version")]
    [InlineData("contains=bundles%2Fcontoso-suite%2F7.1", "is not one application")]
    [InlineData("contains=applications%2Fshop-cart%2F", "is not one application")]
    public async Task TheHubChecksThePathsItself(string query, string expected)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/uploads?name={Uri.EscapeDataString(Shop)}&version=1.4.0&{query}", UriKind.Relative)) { Content = new StringContent(Sbom("container"), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "invented");
        using var response = await _host.Client.SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(expected, await response.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
        Assert.Empty(Hub.Server.Uploads);
    }

    [Fact]
    public async Task TheDatabaseKeepsIt()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        var keys = new Dictionary<KeyPurpose, string>();
        foreach (var purpose in new[] { KeyPurpose.Upload, KeyPurpose.Read })
        {
            keys[purpose] = (await administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest($"tests {purpose}", purpose, new DateOnly(2026, 6, 1)))).Key;
        }

        host.Hub.AddBuild("CONTAINER", Shop, "1.4.0");
        host.Hub.AddBuild("CONTAINER", Shop, "1.5.0");
        VardhallClient Connect(KeyPurpose purpose) => new(host.Client, host.Client.BaseAddress!, keys[purpose]);
        Task SendAsync(string version, params string[] contains) => Connect(KeyPurpose.Upload).UploadAsync(SbomUpload.Create(Encoding.UTF8.GetBytes(Sbom("container")), Shop, version, false, null, contains), Token);
        async Task<IEnumerable<string>> ReadAsync(string version) => (await Connect(KeyPurpose.Read).ListAsync(ItemPath.Parse($"containers/{Shop}/{version}"), false, Token)).Items.Single().Items.Select(x => x.Path);

        await SendAsync("1.4.0", Cart, Reports);
        await SendAsync("1.5.0", Reports);
        await SendAsync("1.4.0");
        var audit = (await administrator.GetAsync<AuditPage>("GET", "api/audit")).Lines.Where(x => x.Subject == $"{Shop}:1.4.0").Select(x => x.After);
        Assert.Equal([null, $"{Cart}\n{Reports}"], audit);
        await host.RestartAsync();
        Assert.Equal([Cart, Reports], await ReadAsync("1.4.0"));

        // Two at the same time leave the list of one of them, and not both
        await Task.WhenAll(Enumerable.Range(0, 6).Select(x => SendAsync("1.4.0", $"applications/shop-cart/{x}", $"applications/shop-reports/{x}")));
        var kept = (await ReadAsync("1.4.0")).ToList();
        Assert.Equal(2, kept.Count);
        Assert.Equal(kept[0].Split('/')[^1], kept[1].Split('/')[^1]);
        Assert.Equal([Reports], await ReadAsync("1.5.0"));

        // The hub has the SBOM although the list could not be kept, so the audit log has to say who sent it
        await host.UseAsync(x => x.GetRequiredService<VardhallDbContext>().Database.ExecuteSqlRawAsync("DROP TABLE container_applications", Token));
        var failure = await Assert.ThrowsAsync<HubException>(() => SendAsync("1.6.0", Cart));
        Assert.Contains("The SBOM was accepted, but", failure.Message, StringComparison.Ordinal);
        await host.UseAsync(async x => Assert.Equal(Cart, (await x.GetRequiredService<VardhallDbContext>().AuditEntries.FirstAsync(e => e.Subject == $"{Shop}:1.6.0", Token)).After));
    }

    private static string Sbom(string type) =>
        $$"""{ "bomFormat": "CycloneDX", "specVersion": "1.6", "metadata": { "component": { "type": "{{type}}", "name": "other" } }, "components": [{ "type": "library", "name": "a" }] }""";

    private async Task UploadAsync(string version = "1.4.0", params string[] contains) =>
        Assert.True(await RunUploadAsync(Sbom("container"), Shop, version, contains) == UploadCommand.Done, _error.ToString());

    private async Task UploadBundleAsync(params (string Name, string Version)[] applications) =>
        Assert.True(await RunUploadAsync(Bundle(applications), "contoso-suite", "8.0", []) == UploadCommand.Done, _error.ToString());

    private static string Bundle(params (string Name, string Version)[] applications)
    {
        var bom = JsonNode.Parse($$"""
            {
              "bomFormat": "CycloneDX", "specVersion": "1.6",
              "metadata": { "component": { "type": "platform", "name": "contoso-suite" }, "properties": [{ "name": "vardhall:bundle", "value": "true" }] },
              "components": [{ "type": "container", "bom-ref": "shop", "name": "{{Shop}}", "version": "1.4.0" }]
            }
            """)!;
        foreach (var (name, version) in applications)
        {
            bom["components"]!.AsArray().Add(new JsonObject { ["type"] = "application", ["bom-ref"] = name, ["name"] = name, ["version"] = version });
        }

        bom["dependencies"] = new JsonArray(new JsonObject { ["ref"] = "shop", ["dependsOn"] = new JsonArray([.. applications.Select(x => JsonValue.Create(x.Name))]) });
        return bom.ToJsonString();
    }

    private Task<int> RunUploadAsync(string content, string name, string version, string[] contains)
    {
        _folder.Write("sbom.json", content);
        return UploadCommand.RunAsync(_host.CreateClient(), new FileInfo(_folder.GetPath("sbom.json")), name, version, false, null, contains, (_, _) => Task.CompletedTask, _output, _error, Token);
    }

    private async Task LinkAsync(string environment)
    {
        _host.Time.Now = EnvironmentFile.Now;
        using var folder = new TemporaryFolder();
        folder.Write("test.json", EnvironmentFile.Create(environment, null, (Shop, "1.4.0")).ToJsonString());
        Assert.True(await LinkCommand.RunAsync(_host.CreateClient(), $"clusters/{environment}", [], new FileInfo(folder.GetPath("test.json")), null, false, _output, _error, Token) != LinkCommand.Failed, _error.ToString());
        await _host.Services.GetRequiredService<LinkWorker>().RunOnceAsync(Token);
    }

    private async Task<string> ShowAsync(string path, bool holders = false)
    {
        _output.GetStringBuilder().Clear();
        Assert.True(await ListCommand.RunAsync(_host.CreateClient(), path, holders, _output, _error, Token) == ListCommand.Done, _error.ToString());
        return TreeText.RemoveTimes(_output.ToString());
    }

    private async Task<T> GetAsync<T>(string address)
    {
        // A reading is kept for a while
        _host.Time.Now = _host.Time.Now.AddMinutes(6);
        return (await _host.Client.GetFromJsonAsync<Answer<T>>(new Uri($"api/{address}", UriKind.Relative), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }, Token))!.Content;
    }

    private sealed class BrokenContents : IContainerContents
    {
        public Task<IReadOnlyList<ContainerContent>> GetAsync(CancellationToken cancellationToken) => throw new Npgsql.NpgsqlException("invented");

        public Task SaveAsync(ContainerContent content, CancellationToken cancellationToken) => throw new Npgsql.NpgsqlException("invented");
    }
}
