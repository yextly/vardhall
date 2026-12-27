using System.Globalization;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.EndOfLifePlugin;

/// <summary>Offers all the products with their support dates, and all the APIs that Kubernetes removes.</summary>
internal sealed class LifecycleService(DailySource<LifecycleProduct> products, DailySource<DeprecatedApi> apis, PluginList plugins) : Lifecycle.LifecycleBase
{
    public override Task GetProducts(ProductsRequest request, IServerStreamWriter<LifecyclePart> responseStream, ServerCallContext context)
    {
        plugins.Require(request.PluginId, PluginKind.Lifecycle);

        return request.PluginId == PluginWebHost.Apis.Id
            ? WriteAsync(apis, "This list is", x => new LifecyclePart { DeprecatedApi = x }, responseStream, context)
            : WriteAsync(products, "The support dates are", x => new LifecyclePart { Product = x }, responseStream, context);
    }

    private static async Task WriteAsync<T>(DailySource<T> source, string content, Func<T, LifecyclePart> create, IServerStreamWriter<LifecyclePart> responseStream, ServerCallContext context)
    {
        var answer = await source.GetAsync(context.CancellationToken).ConfigureAwait(false);

        Task WriteAsync(LifecyclePart part) => responseStream.WriteAsync(part, context.CancellationToken);

        await WriteAsync(new LifecyclePart { Validity = new Validity { ConfirmedAt = answer.ConfirmedAt.ToTimestamp(), ValidFor = answer.ValidFor.ToDuration() } }).ConfigureAwait(false);
        if (answer.Problem != null)
        {
            var day = answer.ConfirmedAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            await WriteAsync(new LifecyclePart { Problem = $"{answer.Problem} {content} from {day}." }).ConfigureAwait(false);
        }

        foreach (var item in answer.Items)
        {
            await WriteAsync(create(item)).ConfigureAwait(false);
        }
    }
}
