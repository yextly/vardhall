using Grpc.Core;
using Yextly.Vardhall.Collector.Kubernetes;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.KubernetesPlugin;

/// <summary>Offers all the APIs that Kubernetes removes.</summary>
internal sealed class PlatformService(DailySource<Retirement> apis, PluginList plugins) : Platforms.PlatformsBase
{
    public override async Task GetRetirements(RetirementsRequest request, IServerStreamWriter<RetirementsPart> responseStream, ServerCallContext context)
    {
        plugins.Require(request.PluginId, PluginKind.Platform);
        var answer = await apis.GetAsync(context.CancellationToken).ConfigureAwait(false);

        Task WriteAsync(RetirementsPart part) => responseStream.WriteAsync(part, context.CancellationToken);

        await WriteAsync(new RetirementsPart { Validity = answer.CreateValidity() }).ConfigureAwait(false);
        await WriteAsync(new RetirementsPart { Platform = new Platform { PurlPrefix = KubernetesApi.PurlPrefix } }).ConfigureAwait(false);
        if (answer.DescribeProblem("This list is") is { } problem)
        {
            await WriteAsync(new RetirementsPart { Problem = problem }).ConfigureAwait(false);
        }

        if (answer.Failure is { } failure)
        {
            await WriteAsync(new RetirementsPart { Failure = failure }).ConfigureAwait(false);
        }

        foreach (var api in answer.Items)
        {
            await WriteAsync(new RetirementsPart { Retirement = api }).ConfigureAwait(false);
        }
    }
}
