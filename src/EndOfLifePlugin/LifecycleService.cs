using Grpc.Core;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.EndOfLifePlugin;

/// <summary>Offers all the products with their support dates.</summary>
internal sealed class LifecycleService(DailySource<LifecycleProduct> products, PluginList plugins) : Lifecycle.LifecycleBase
{
    public override async Task GetProducts(ProductsRequest request, IServerStreamWriter<LifecyclePart> responseStream, ServerCallContext context)
    {
        plugins.Require(request.PluginId, PluginKind.Lifecycle);
        var answer = await products.GetAsync(context.CancellationToken).ConfigureAwait(false);

        Task WriteAsync(LifecyclePart part) => responseStream.WriteAsync(part, context.CancellationToken);

        await WriteAsync(new LifecyclePart { Validity = answer.CreateValidity() }).ConfigureAwait(false);
        if (answer.DescribeProblem("The support dates are") is { } problem)
        {
            await WriteAsync(new LifecyclePart { Problem = problem }).ConfigureAwait(false);
        }

        if (answer.Failure is { } failure)
        {
            await WriteAsync(new LifecyclePart { Failure = failure }).ConfigureAwait(false);
        }

        foreach (var product in answer.Items)
        {
            await WriteAsync(new LifecyclePart { Product = product }).ConfigureAwait(false);
        }
    }
}
