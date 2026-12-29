using System.Security.Claims;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Limits;

/// <summary>What the pages ask about the limits.</summary>
internal static class LimitApi
{
    public static void Map(RouteGroupBuilder api, SignInSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // Every reader, because everybody has to see what is less strict here
        api.MapGet("/limits", async (RequestLimits reader, TimeProvider clock, CancellationToken token) =>
        {
            var limits = await reader.GetAsync(token).ConfigureAwait(false);
            return Results.Ok(new Answer<LimitList> { ReadAt = clock.GetUtcNow(), Problems = [.. limits.All.Where(x => x.IsIgnored).Select(DescribeIgnored)], Content = new LimitList(limits.Version, limits.All) });
        });

        // Nobody is known by name, and there is no place to keep them
        if (!settings.IsOn)
        {
            return;
        }

        api.MapPut("/limits", async (HttpRequest request, ClaimsPrincipal user, LimitService limits, CancellationToken token) =>
            await LimitRequest.ReadAsync(request, token).ConfigureAwait(false) is not { } change
                ? SignInApi.Fail(StatusCodes.Status400BadRequest, "The change says something that this version of Vardhall does not know, or says it twice.")
                : await limits.ChangeAsync(user, change, token).ConfigureAwait(false) is var (status, reason) ? SignInApi.Fail(status, reason) : Results.NoContent())
            .RequireAuthorization(Access.Administrator);
    }

    private static string DescribeIgnored(LimitInfo limit) => $"The stored value of {limit.Name} is not accepted by this version of Vardhall, so its default of {LimitDefinition.Write(limit.Default)} counts.";
}
