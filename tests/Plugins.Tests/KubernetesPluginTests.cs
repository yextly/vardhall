using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yextly.Vardhall.KubernetesPlugin;
using Yextly.Vardhall.Hub.Tests;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Plugins.Tests;

/// <summary>With a list as Pluto writes it.</summary>
public sealed class KubernetesPluginTests : PluginContractTests, IDisposable
{
    private const string Address = "http://apis.internal.example.com/versions.yaml";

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
                new Retirement
                {
                    Id = "policy/v1beta1 PodDisruptionBudget",
                    Name = "policy/v1beta1 PodDisruptionBudget",
                    // As "vardhall apis" writes it
                    Purl = "pkg:generic/kubernetes-api/policy/PodDisruptionBudget@v1beta1",
                    Deprecated = new Milestone { Release = "1.21" },
                    Retired = new Milestone { Release = "1.25" },
                    Replacement = "policy/v1",
                    ReplacementSince = new Milestone { Release = "1.21" },
                    Link = "https://kubernetes.io/docs/reference/using-api/deprecation-guide/#v1-25",
                },
                new Retirement { Id = "v1 Example", Name = "v1 Example", Purl = "pkg:generic/kubernetes-api/core/Example@v1", Deprecated = new Milestone { Release = "1.33" } },
            ],
            parts.Skip(2).Select(x => x.Retirement));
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

        Assert.Equal("1.24", Assert.Single(await ReadAsync(plugin), x => x.Retirement != null).Retirement.Retired.Release);
    }

    [Theory]
    [InlineData("<html>")]
    [InlineData("")]
    [InlineData("deprecated-versions: []")]
    [InlineData("deprecated-versions:\n  - version: [")]
    [InlineData("deprecated-versions:\n  - version: !!a]b v1")]
    [InlineData("deprecated-versions:\n  - { version: v1,\nkind: a: b }")]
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

        Assert.EndsWith("This list is from 2026-01-01.", parts[2].Problem, StringComparison.Ordinal);
        Assert.Equal(("The list of Pluto", SourceFailureKind.UnusableAnswer), (parts[3].Failure.Source, parts[3].Failure.Kind));
        Assert.Equal(2, parts.Count(x => x.Retirement != null));
    }

    [Theory]
    [InlineData("versions.yaml")]
    [InlineData("file:///versions.yaml")]
    public void AWrongAddressStopsTheStart(string value) => Assert.Throws<PluginException>(() => PluginWebHost.Create([.. TestedPlugin.Options, "--list", value]));

    private protected override Task<TestedPlugin> StartAsync() => TestedPlugin.StartAsync(
        PluginWebHost.Create([.. TestedPlugin.Options, "--list", Address], services =>
        {
            services.AddSingleton<HttpMessageHandler>(_source);
            services.AddSingleton<TimeProvider>(_clock);
            services.AddLogging(x => x.ClearProviders());
        }),
        () => _source.IsDown = true,
        () => _source.BlockAsync(),
        "internal.example.com");

    private static Task<List<RetirementsPart>> ReadAsync(TestedPlugin plugin) =>
        TestedPlugin.ReadAsync(plugin.Platforms.GetRetirements(new RetirementsRequest { PluginId = "kubernetes" }, TestedPlugin.Headers()));

    private sealed class Source : HttpMessageHandler
    {
        private readonly TaskCompletionSource _isGivenUp = new();
        private bool _isBlocked;

        public string Content { get; set; } = List;

        public bool IsDown { get; set; }

        public Task BlockAsync()
        {
            _isBlocked = true;
            return _isGivenUp.Task;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(Address, request.RequestUri?.AbsoluteUri);
            if (_isBlocked)
            {
                await using var registration = cancellationToken.Register(() => _isGivenUp.TrySetResult());
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return new HttpResponseMessage(IsDown ? HttpStatusCode.BadGateway : HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(Content)) };
        }
    }
}
