using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Plugins.Tests;

/// <summary>A plugin that is not Dependency-Track, so the contract and its tests do not depend on it.</summary>
public sealed class InventedPluginTests : PluginContractTests
{
    private protected override Task<TestedPlugin> StartAsync()
    {
        var source = new Source();
        var app = PluginServer.Create(
            TestedPlugin.Options,
            [new PluginDescription { Id = "invented", Name = "Invented", ContractVersion = PluginServer.ContractVersion, Kinds = { PluginKind.CveFindings } }],
            services => services.AddSingleton(source),
            endpoints => endpoints.MapGrpcService<Findings>());

        return TestedPlugin.StartAsync(
            app,
            () => source.Read = _ => throw new PluginException("The source cannot be reached.", new InvalidOperationException("The secret address"), canPassByItself: true),
            () =>
            {
                var isGivenUp = new TaskCompletionSource();
                source.Read = async token =>
                {
                    await using var registration = token.Register(() => isGivenUp.TrySetResult());
                    await Task.Delay(Timeout.Infinite, token);
                };
                return isGivenUp.Task;
            },
            "secret address");
    }

    [Fact]
    public async Task AnUnexpectedFailureSaysOnlyThatThereWasOne()
    {
        var source = new Source { Read = _ => throw new InvalidOperationException("The secret address") };
        var app = PluginServer.Create(
            TestedPlugin.Options,
            [new PluginDescription { Id = "invented", Kinds = { PluginKind.CveFindings } }],
            services => services.AddSingleton(source),
            endpoints => endpoints.MapGrpcService<Findings>());
        await using var plugin = await TestedPlugin.StartAsync(app, () => { }, () => Task.CompletedTask);

        var failure = await Assert.ThrowsAsync<RpcException>(() => TestedPlugin.ReadAsync(plugin.Findings.GetFindings(new FindingsRequest { PluginId = "invented" }, TestedPlugin.Headers())));

        Assert.Equal(StatusCode.Internal, failure.StatusCode);
        Assert.DoesNotContain("secret", failure.Status.Detail, StringComparison.Ordinal);
    }

    private sealed class Source
    {
        public Func<CancellationToken, Task> Read { get; set; } = _ => Task.CompletedTask;
    }

    private sealed class Findings(Source source, PluginList plugins) : CveFindings.CveFindingsBase
    {
        public override async Task GetFindings(FindingsRequest request, IServerStreamWriter<FindingsPart> responseStream, ServerCallContext context)
        {
            plugins.Require(request.PluginId, PluginKind.CveFindings);
            await source.Read(context.CancellationToken);

            await responseStream.WriteAsync(new FindingsPart { Validity = new Validity { ValidFor = TimeSpan.FromHours(1).ToDuration() } });
            await responseStream.WriteAsync(new FindingsPart { Build = new BuildResult { BuildId = "1", Outcome = Outcome.Checked } });
            await responseStream.WriteAsync(new FindingsPart { Build = new BuildResult { BuildId = "2", Outcome = Outcome.NotChecked, Reason = "It is too old." } });
            await responseStream.WriteAsync(new FindingsPart { Vulnerability = new Vulnerability { Id = "a", Number = "CVE-2026-1", Numbers = { "CVE-2026-1" }, Source = "Invented" } });
            await responseStream.WriteAsync(new FindingsPart { Finding = new Finding { BuildId = "1", VulnerabilityId = "a", Component = new Component { Name = "log" }, FoundAt = new Timestamp() } });
        }

        public override async Task<AffectedBuilds> FindVulnerability(VulnerabilityRequest request, ServerCallContext context)
        {
            plugins.Require(request.PluginId, PluginKind.CveFindings);
            PluginList.RequireArgument(request.Number.Length > 0, "The number is missing.");
            await source.Read(context.CancellationToken);

            return request.Number.Equals("CVE-2026-1", StringComparison.OrdinalIgnoreCase) ? new AffectedBuilds { IsKnown = true, Numbers = { "CVE-2026-1" }, BuildIds = { "1" } } : new AffectedBuilds();
        }
    }
}
