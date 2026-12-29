namespace Yextly.Vardhall.Hub.Limits;

/// <summary>The limits for one request, or one run of the background work. They stay the same until its end, also when somebody changes them meanwhile.</summary>
internal sealed class RequestLimits(LimitCache cache)
{
    private InstanceLimits? _limits;

    public async ValueTask<InstanceLimits> GetAsync(CancellationToken cancellationToken) => _limits ??= await cache.GetAsync(cancellationToken).ConfigureAwait(false);
}
