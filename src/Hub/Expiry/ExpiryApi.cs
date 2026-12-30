using System.Security.Claims;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Expiry;

/// <summary>Changes what the expiry does.</summary>
internal static class ExpiryApi
{
    public static void Map(RouteGroupBuilder api, SignInSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // Nobody is known by name, and there is no place to keep it
        if (!settings.IsOn)
        {
            return;
        }

        api.MapPut("/expiry", async (ExpiryChange change, ClaimsPrincipal user, ExpiryService expiry, CancellationToken token) =>
            await expiry.ChangeAsync(user, change.Mode, token).ConfigureAwait(false) is var (status, reason) ? SignInApi.Fail(status, reason) : Results.NoContent())
            .RequireAuthorization(Permissions.ExpiryWrite);
    }
}
