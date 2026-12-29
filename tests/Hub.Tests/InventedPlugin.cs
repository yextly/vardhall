using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>A second source of findings, which knows nothing about Dependency-Track.</summary>
internal sealed class InventedPlugin : IAsyncDisposable
{
    private WebApplication? _app;

    public PluginDescription Description { get; } = new() { Id = "invented", Name = "Invented scanner", ContractVersion = PluginServer.ContractVersion, Kinds = { PluginKind.CveFindings } };

    /// <summary>What it says about everything.</summary>
    public List<FindingsPart> Parts { get; } = [];

    /// <summary>After this many parts the answer fails. Null when it does not.</summary>
    public int? FailsAfter { get; set; }

    /// <summary>For one that also knows which builds there are. Its description has to say so.</summary>
    public List<Build> Builds { get; } = [];

    public bool IsWithoutBuilds { get; set; }

    public AffectedBuilds Affected { get; set; } = new();

    public Status Failure { get; set; } = new(StatusCode.Unavailable, "The scanner has a pause.");

    /// <summary>The container says that it has no plugin at all.</summary>
    public bool IsEmpty { get; set; }

    /// <summary>How often anything but the description was asked.</summary>
    public int Requests { get; private set; }

    public string Address { get; private set; } = "";

    public async Task StartAsync()
    {
        _app = PluginServer.Create(
            ["--urls", "http://127.0.0.1:0"],
            IsEmpty ? [] : [Description],
            x => x.AddSingleton(this).AddLogging(l => l.ClearProviders()),
            x =>
            {
                x.MapGrpcService<Service>();
                x.MapGrpcService<InventoryService>();
            });
        await _app.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        Address = _app.Urls.Single();
    }

    public void AddBuild(Guid build, bool isChecked = true, bool knowsUnchecked = false) =>
        Parts.Add(new FindingsPart { Build = new BuildResult { BuildId = build.ToString(), Outcome = isChecked ? Outcome.Checked : Outcome.NotChecked, KnowsUnchecked = knowsUnchecked } });

    public void AddFinding(Guid build, string number, string name, string version, string purl)
    {
        if (!Parts.Exists(x => x.Vulnerability?.Id == number))
        {
            Parts.Add(new FindingsPart { Vulnerability = new Vulnerability { Id = number, Number = number, Source = "NVD", Severity = Severity.Critical, Score = 9.8 } });
        }

        Parts.Add(new FindingsPart { Finding = new Finding { BuildId = build.ToString(), VulnerabilityId = number, Component = new Component { Name = name, Version = version, Purl = purl } } });
    }

    public ValueTask DisposeAsync() => _app?.DisposeAsync() ?? ValueTask.CompletedTask;

    private sealed class InventoryService(InventedPlugin plugin) : Inventory.InventoryBase
    {
        public override async Task GetBuilds(BuildsRequest request, IServerStreamWriter<BuildsPart> responseStream, ServerCallContext context)
        {
            if (plugin.IsWithoutBuilds)
            {
                throw new RpcException(plugin.Failure);
            }

            foreach (var build in plugin.Builds)
            {
                await responseStream.WriteAsync(new BuildsPart { Build = build }, context.CancellationToken).ConfigureAwait(false);
            }
        }
    }

    private sealed class Service(InventedPlugin plugin) : CveFindings.CveFindingsBase
    {
        public override async Task GetFindings(FindingsRequest request, IServerStreamWriter<FindingsPart> responseStream, ServerCallContext context)
        {
            plugin.Requests++;
            foreach (var part in plugin.Parts.Take(plugin.FailsAfter ?? int.MaxValue))
            {
                await responseStream.WriteAsync(part, context.CancellationToken).ConfigureAwait(false);
            }

            if (plugin.FailsAfter != null)
            {
                throw new RpcException(plugin.Failure);
            }
        }

        public override Task<AffectedBuilds> FindVulnerability(VulnerabilityRequest request, ServerCallContext context)
        {
            plugin.Requests++;
            return plugin.FailsAfter == null ? Task.FromResult(plugin.Affected) : throw new RpcException(plugin.Failure);
        }
    }
}
