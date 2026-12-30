using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>A source of support dates with invented products.</summary>
internal sealed class SupportPlugin : IAsyncDisposable
{
    private WebApplication? _app;

    public string Id { get; init; } = "dates";

    /// <summary>Sent before the products.</summary>
    public List<LifecyclePart> Others { get; } = [];

    public List<LifecycleProduct> Products { get; } = [];

    public Validity Validity { get; } = new() { ValidFor = TimeSpan.FromDays(1).ToDuration() };

    public bool IsFailing { get; set; }

    /// <summary>The cause when it fails.</summary>
    public SourceFailure? Failure { get; set; }

    /// <summary>The answer waits for this.</summary>
    public Task Gate { get; set; } = Task.CompletedTask;

    public int Requests { get; private set; }

    public string Address { get; private set; } = "";

    public async Task StartAsync()
    {
        _app = PluginServer.Create(
            ["--urls", "http://127.0.0.1:0"],
            [new PluginDescription { Id = Id, Name = "Invented dates", ContractVersion = PluginServer.ContractVersion, Kinds = { PluginKind.Lifecycle } }],
            x => x.AddSingleton(this).AddLogging(l => l.ClearProviders()),
            x => x.MapGrpcService<Service>());
        await _app.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        Address = _app.Urls.Single();
    }

    /// <param name="id">Its id and name.</param>
    /// <param name="purl">What identifies it. Null for an operating system.</param>
    /// <param name="releases">The version of each line and its last day. An empty day is an open end, and "ended" one that nobody knows.</param>
    public LifecycleProduct Add(string id, string? purl, params (string Version, string LastDay)[] releases)
    {
        var product = new LifecycleProduct { Id = id, Name = id, IsOperatingSystem = purl == null };
        if (purl != null)
        {
            product.Purls.Add(purl);
        }

        product.Releases.AddRange(releases.Select(x => new LifecycleRelease
        {
            Version = x.Version,
            Name = x.Version,
            SecuritySupport = x.LastDay == "ended" ? new SupportEnd { HasEnded = true } : new SupportEnd { LastDay = x.LastDay },
        }));
        Products.Add(product);
        return product;
    }

    /// <summary>Nothing answers at its address any more.</summary>
    public Task StopAsync() => _app!.StopAsync(TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() => _app?.DisposeAsync() ?? ValueTask.CompletedTask;

    private sealed class Service(SupportPlugin plugin) : Lifecycle.LifecycleBase
    {
        public override async Task GetProducts(ProductsRequest request, IServerStreamWriter<LifecyclePart> responseStream, ServerCallContext context)
        {
            plugin.Requests++;
            await plugin.Gate.WaitAsync(context.CancellationToken).ConfigureAwait(false);
            if (plugin.IsFailing)
            {
                throw new PluginException("The source has a pause.", canPassByItself: true) { Failure = plugin.Failure };
            }

            await responseStream.WriteAsync(new LifecyclePart { Validity = plugin.Validity }).ConfigureAwait(false);
            foreach (var part in plugin.Others)
            {
                await responseStream.WriteAsync(part).ConfigureAwait(false);
            }

            foreach (var product in plugin.Products)
            {
                await responseStream.WriteAsync(new LifecyclePart { Product = product }).ConfigureAwait(false);
            }
        }
    }
}
