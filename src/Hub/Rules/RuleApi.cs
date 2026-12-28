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
            (change.Mode is { } mode) && await rules.ChangeAsync(user, kind, mode, token).ConfigureAwait(false) ? Results.NoContent() : SignInApi.Fail(StatusCodes.Status400BadRequest, "There is no such rule, or it cannot be set to this."))
            .RequireAuthorization(Access.Decide);
    }
}
