using System.Net;
using System.Text;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yextly.Vardhall.EndOfLifePlugin;
using Yextly.Vardhall.Hub.Tests;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Plugins.Tests;

/// <summary>The second plugin in the container of the support dates, with a list as Pluto writes it.</summary>
public sealed class KubernetesApisPluginTests : IDisposable
{
    private const string List = """
        # A comment
        deprecated-versions:
          - version: policy/v1beta1
            kind: PodDisruptionBudget
            deprecated-in: v1.21.0
            removed-in: v1.25.0
            replacement-api: policy/v1
            replacement-available-in: v1.21.0
            component: k8s
          - version: v1
            kind: Example
            deprecated-in: v1.33.0
            removed-in: ""
            component: k8s
          - version: example.com/v1alpha1
            kind: Issuer
            removed-in: v0.11.0
            component: another-program
        target-versions:
          k8s: v1.25.0
        """;

    private readonly Source _source = new();
    private readonly ManualTime _clock = new();

    public void Dispose() => _source.Dispose();

    [Fact]
    public async Task ItGivesOnlyTheApisOfKubernetes()
    {
        await using var plugin = await StartAsync();

        var parts = await ReadAsync(plugin);

        Assert.Equal(_clock.Now, parts[0].Validity.ConfirmedAt.ToDateTimeOffset());
        Assert.Equal(
            [
                new DeprecatedApi { Group = "policy", Version = "v1beta1", Kind = "PodDisruptionBudget", DeprecatedIn = "1.21", RemovedIn = "1.25", Replacement = "policy/v1", ReplacementSince = "1.21" },
                new DeprecatedApi { Version = "v1", Kind = "Example", DeprecatedIn = "1.33" },
            ],
            parts.Skip(1).Select(x => x.DeprecatedApi));
    }

    /// <summary>The real list has the policy of the audit log twice.</summary>
    [Theory]
    [InlineData("v1.24.0", "v1.25.0")]
    [InlineData("v1.25.0", "v1.24.0")]
    [InlineData("\"\"", "v1.24.0")]
    [InlineData("v1.24.0", "\"\"")]
    public async Task OfTwoEntriesForOneApiTheEarlierRemovalCounts(string first, string second)
    {
        _source.Content = $"""
            deprecated-versions:
              - {"{"} version: audit.k8s.io/v1beta1, kind: Policy, removed-in: {first}, component: k8s {"}"}
              - {"{"} version: audit.k8s.io/v1beta1, kind: Policy, removed-in: {second}, component: k8s {"}"}
            """;
        await using var plugin = await StartAsync();

        Assert.Equal("1.24", Assert.Single(await ReadAsync(plugin), x => x.DeprecatedApi != null).DeprecatedApi.RemovedIn);
    }

    [Theory]
    [InlineData("<html>")]
    [InlineData("")]
    [InlineData("deprecated-versions: []")]
    [InlineData("deprecated-versions:\n  - version: [")]
    [InlineData("deprecated-versions:\n  - text")]
    [InlineData("deprecated-versions:\n  - { version: v1, component: k8s }")]
    [InlineData("deprecated-versions:\n  - { kind: Example, component: k8s }")]
    [InlineData("deprecated-versions:\n  - { version: a/b/v1, kind: Example, component: k8s }")]
    [InlineData("deprecated-versions:\n  - { version: v1, kind: Example, removed-in: soon, component: k8s }")]
    public async Task AListThatCannotBeReadIsNotUsed(string content)
    {
        await using var plugin = await StartAsync();
        await ReadAsync(plugin);

        _source.Content = content;
        _clock.Now += DailySource.Lifetime;
        var parts = await ReadAsync(plugin);

        Assert.EndsWith("This list is from 2026-01-01.", parts[1].Problem, StringComparison.Ordinal);
        Assert.Equal(2, parts.Count(x => x.DeprecatedApi != null));
    }

    [Fact]
    public async Task EachSourceFailsAlone()
    {
        _source.AreDatesDown = true;
        await using var plugin = await StartAsync();

        await Assert.ThrowsAsync<RpcException>(() => ReadAsync(plugin, "endoflife-date"));

        Assert.Equal(3, (await ReadAsync(plugin)).Count);
    }

    private Task<TestedPlugin> StartAsync() => TestedPlugin.StartAsync(
        PluginWebHost.Create([.. TestedPlugin.Options, "--endoflife-date", "http://dates.example.com/full", "--kubernetes-apis", "http://apis.example.com/versions.yaml"], services =>
        {
            services.AddSingleton<HttpMessageHandler>(_source);
            services.AddSingleton<TimeProvider>(_clock);
            services.AddLogging(x => x.ClearProviders());
        }),
        () => { },
        () => Task.CompletedTask);

    private static Task<List<LifecyclePart>> ReadAsync(TestedPlugin plugin, string id = "kubernetes-apis") =>
        TestedPlugin.ReadAsync(plugin.Lifecycle.GetProducts(new ProductsRequest { PluginId = id }, TestedPlugin.Headers()));

    private sealed class Source : HttpMessageHandler
    {
        public string Content { get; set; } = List;

        public bool AreDatesDown { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isList = request.RequestUri?.AbsoluteUri == "http://apis.example.com/versions.yaml";
            Assert.True(isList || AreDatesDown);
            return Task.FromResult(new HttpResponseMessage(isList ? HttpStatusCode.OK : HttpStatusCode.BadGateway) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(Content)) });
        }
    }
}
