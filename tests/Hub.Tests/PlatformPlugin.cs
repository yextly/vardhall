using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>A platform with invented parts.</summary>
internal sealed class PlatformPlugin(string id, string name, string prefix) : IAsyncDisposable
{
    private WebApplication? _app;

    public List<Retirement> Retirements { get; } = [];

    /// <summary>Null when the plugin does not say it.</summary>
    public string? Prefix { get; set; } = prefix;

    public bool IsFailing { get; set; }

    public Validity Validity { get; } = new() { ValidFor = TimeSpan.FromDays(1).ToDuration() };

    public string Address { get; private set; } = "";

    public async Task StartAsync()
    {
        _app = PluginServer.Create(
            ["--urls", "http://127.0.0.1:0"],
            [new PluginDescription { Id = id, Name = name, ContractVersion = PluginServer.ContractVersion, Kinds = { PluginKind.Platform } }],
            x => x.AddSingleton(this).AddLogging(l => l.ClearProviders()),
            x => x.MapGrpcService<Service>());
        await _app.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        Address = _app.Urls.Single();
    }

    public ValueTask DisposeAsync() => _app?.DisposeAsync() ?? ValueTask.CompletedTask;

    private sealed class Service(PlatformPlugin plugin) : Platforms.PlatformsBase
    {
        public override async Task GetRetirements(RetirementsRequest request, IServerStreamWriter<RetirementsPart> responseStream, ServerCallContext context)
        {
            if (plugin.IsFailing)
            {
                throw new PluginException("The source has a pause.", canPassByItself: true);
            }

            await responseStream.WriteAsync(new RetirementsPart { Validity = plugin.Validity }).ConfigureAwait(false);
            if (plugin.Prefix is { } start)
            {
                await responseStream.WriteAsync(new RetirementsPart { Platform = new Platform { PurlPrefix = start } }).ConfigureAwait(false);
            }

            foreach (var retirement in plugin.Retirements)
            {
                await responseStream.WriteAsync(new RetirementsPart { Retirement = retirement }).ConfigureAwait(false);
            }
        }
    }
}
