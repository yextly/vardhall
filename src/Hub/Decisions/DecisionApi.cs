using System.Security.Claims;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Decisions;

/// <summary>What the pages ask to change decisions.</summary>
internal static class DecisionApi
{
    public static void Map(RouteGroupBuilder api, SignInSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // Nobody is known by name, and there is no place to keep a decision
        if (!settings.IsOn)
        {
            return;
        }

        var group = api.MapGroup("/decisions").RequireAuthorization(Access.Decide);
        group.MapPost("", async (DecisionRequest request, ClaimsPrincipal user, DecisionService decisions, CancellationToken token) =>
        {
            try
            {
                return await decisions.MakeAsync(user, request, token).ConfigureAwait(false) is var (status, reason) ? SignInApi.Fail(status, reason) : Results.NoContent();
            }
            catch (PluginFailureException ex)
            {
                return SignInApi.Fail(StatusCodes.Status503ServiceUnavailable, ex.Message);
            }
        });
        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal user, DecisionService decisions, CancellationToken token) =>
            await decisions.UndoAsync(user, id, token).ConfigureAwait(false) ? Results.NoContent() : SignInApi.Fail(StatusCodes.Status404NotFound, "There is no such decision, or somebody undid it already."));
    }
}
