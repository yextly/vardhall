using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>A source of fixes with invented packages.</summary>
internal sealed class FixesPlugin : IAsyncDisposable
{
    private WebApplication? _app;

    public List<PackageFixes> Packages { get; } = [];

    public bool IsFailing { get; set; }

    /// <summary>When the maker last confirmed the fixes. Null for now.</summary>
    public DateTimeOffset? ConfirmedAt { get; set; }

    /// <summary>The ages in the questions.</summary>
    public List<TimeSpan> Ages { get; } = [];

    /// <summary>The answer waits for this.</summary>
    public Task Gate { get; set; } = Task.CompletedTask;

    public string Address { get; private set; } = "";

    public async Task StartAsync()
    {
        _app = PluginServer.Create(
            ["--urls", "http://127.0.0.1:0"],
            [new PluginDescription { Id = "fixes", Name = "Invented fixes", ContractVersion = PluginServer.ContractVersion, Kinds = { PluginKind.Fixes } }],
            x => x.AddSingleton(this).AddLogging(l => l.ClearProviders()),
            x => x.MapGrpcService<Service>());
        await _app.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        Address = _app.Urls.Single();
    }

    public void Add(string release, string name, string number, string version, string link = "https://example.com/fix") =>
        Packages.Add(new PackageFixes { Release = release, Name = name, Fixes = { new Fix { Number = number, Version = version, Link = link } } });

    public ValueTask DisposeAsync() => _app?.DisposeAsync() ?? ValueTask.CompletedTask;

    private sealed class Service(FixesPlugin plugin) : Fixes.FixesBase
    {
        public override async Task GetFixes(FixesRequest request, IServerStreamWriter<FixesPart> responseStream, ServerCallContext context)
        {
            plugin.Ages.Add(request.MaximumAge.ToTimeSpan());
            await plugin.Gate.WaitAsync(context.CancellationToken).ConfigureAwait(false);
            if (plugin.IsFailing)
            {
                throw new PluginException("The maker has a pause.", canPassByItself: true);
            }

            await responseStream.WriteAsync(new FixesPart { Validity = new Validity { ValidFor = TimeSpan.FromMinutes(1).ToDuration(), ConfirmedAt = plugin.ConfirmedAt?.ToTimestamp() } }).ConfigureAwait(false);
            foreach (var package in plugin.Packages)
            {
                await responseStream.WriteAsync(new FixesPart { Package = package }).ConfigureAwait(false);
            }
        }
    }
}
