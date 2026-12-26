using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Yextly.Vardhall.Hub.SignIn;

/// <summary>Keeps attempts to get in from using up the host. Whoever is signed in never waits here.</summary>
/// <remarks>
/// One client can use up only its own attempts. The turns are for all clients together, so a client gets one only after its whole request was
/// read. Otherwise a few slow ones could keep all turns.
/// </remarks>
internal sealed class SignInLimits : IDisposable
{
    public const int AttemptsPerMinute = 30;

    /// <summary>For all the IPv6 networks of one customer together, who can have thousands.</summary>
    public const int AttemptsPerMinuteOfSite = 120;

    /// <summary>Each one needs a connection to the database and a processor, and the pages need them too.</summary>
    public const int AttemptsAtOnce = 8;

    /// <summary>In bytes. A user name, a password and a code need much less.</summary>
    public const int MaximumRequest = 16 * 1024;

    private const string Policy = "sign-in";
    private const int MaximumWaiting = 200;
    private const int RetrySeconds = 60;

    private readonly ConcurrencyLimiter _turns = new(new ConcurrencyLimiterOptions
    {
        PermitLimit = AttemptsAtOnce,
        QueueLimit = MaximumWaiting,
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
    });

    private readonly PartitionedRateLimiter<HttpContext> _sites = PartitionedRateLimiter.Create<HttpContext, string>(context => ClientAddress.ReadSite(context) is { } site
        ? RateLimitPartition.GetSlidingWindowLimiter(site, _ => CreateWindow(AttemptsPerMinuteOfSite))
        : RateLimitPartition.GetNoLimiter(""));

    public static void Configure(RateLimiterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.AddPolicy(Policy, context => RateLimitPartition.GetSlidingWindowLimiter(ClientAddress.ReadNetwork(context), _ => CreateWindow(AttemptsPerMinute)));
        options.OnRejected = (context, _) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return new ValueTask(RefuseClient(context.HttpContext).ExecuteAsync(context.HttpContext));
        };
    }

    /// <summary>For every address where somebody without a session makes the host check something.</summary>
    public static void Apply(IEndpointConventionBuilder addresses) =>
        addresses.RequireRateLimiting(Policy).WithMetadata(new RequestSizeLimitAttribute(MaximumRequest)).AddEndpointFilter(WaitForTurnAsync);

    public void Dispose()
    {
        _turns.Dispose();
        _sites.Dispose();
    }

    private static SlidingWindowRateLimiterOptions CreateWindow(int attempts) => new() { PermitLimit = attempts, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6 };

    private static IResult RefuseClient(HttpContext context)
    {
        context.Response.Headers.RetryAfter = RetrySeconds.ToString(CultureInfo.InvariantCulture);
        return SignInApi.Fail(StatusCodes.Status429TooManyRequests, "There were too many attempts from your network. Wait a minute, and try again.");
    }

    private static async ValueTask<object?> WaitForTurnAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var request = context.HttpContext;
        var limits = request.RequestServices.GetRequiredService<SignInLimits>();
        using var site = limits._sites.AttemptAcquire(request);
        if (!site.IsAcquired)
        {
            return RefuseClient(request);
        }

        using var turn = await limits._turns.AcquireAsync(1, request.RequestAborted).ConfigureAwait(false);
        return turn.IsAcquired
            ? await next(context).ConfigureAwait(false)
            : SignInApi.Fail(StatusCodes.Status503ServiceUnavailable, "Too many people sign in at the moment. Wait a minute, and try again.");
    }
}
