using System.Security.Claims;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>What the page asks to change rules.</summary>
internal static class RuleApi
{
    public static void Map(RouteGroupBuilder api, SignInSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // Nobody is known by name, and there is no place to keep it
        if (!settings.IsOn)
        {
            return;
        }

        api.MapPut("/rules/{kind}", async (RuleKind kind, RuleChange change, ClaimsPrincipal user, RuleService rules, CancellationToken token) =>
            await rules.ChangeAsync(user, kind, change.Mode, token).ConfigureAwait(false) is var (status, reason) ? SignInApi.Fail(status, reason) : Results.NoContent())
            .RequireAuthorization(Access.Decide);
    }
}
