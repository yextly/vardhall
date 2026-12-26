using System.Globalization;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.EndOfLifePlugin;

/// <summary>Offers all the products with their support dates.</summary>
internal sealed class LifecycleService(ProductSource source, PluginList plugins) : Lifecycle.LifecycleBase
{
    public override async Task GetProducts(ProductsRequest request, IServerStreamWriter<LifecyclePart> responseStream, ServerCallContext context)
    {
        plugins.Require(request.PluginId, PluginKind.Lifecycle);

        var answer = await source.GetAsync(context.CancellationToken).ConfigureAwait(false);

        Task WriteAsync(LifecyclePart part) => responseStream.WriteAsync(part, context.CancellationToken);

        await WriteAsync(new LifecyclePart { Validity = new Validity { ConfirmedAt = answer.ConfirmedAt.ToTimestamp(), ValidFor = answer.ValidFor.ToDuration() } }).ConfigureAwait(false);
        if (answer.Problem != null)
        {
            var day = answer.ConfirmedAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            await WriteAsync(new LifecyclePart { Problem = $"{answer.Problem} The support dates are from {day}." }).ConfigureAwait(false);
        }

        foreach (var product in answer.Products)
        {
            await WriteAsync(new LifecyclePart { Product = product }).ConfigureAwait(false);
        }
    }
}
