using System.Security.Claims;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Decisions;

/// <summary>What the pages ask to change exceptions.</summary>
internal static class ExceptionApi
{
    public static void Map(RouteGroupBuilder api, SignInSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // Nobody is known by name, and there is no place to keep an exception
        if (!settings.IsOn)
        {
            return;
        }

        var group = api.MapGroup("/exceptions").RequireAuthorization(Permissions.ExceptionsWrite);
        group.MapPost("", async (ExceptionRequest request, ClaimsPrincipal user, ExceptionService exceptions, CancellationToken token) =>
        {
            try
            {
                return Answer(await exceptions.MakeAsync(user, request, token).ConfigureAwait(false));
            }
            catch (PluginFailureException ex)
            {
                return Api.Hide(Api.FailUnavailable(ex), user, settings) as IResult;
            }
        });
        group.MapPost("/{id:guid}/review", async (Guid id, ExceptionReview review, ClaimsPrincipal user, ExceptionService exceptions, CancellationToken token) =>
            Answer(await exceptions.ReviewAsync(user, id, review, token).ConfigureAwait(false)));
        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal user, ExceptionService exceptions, CancellationToken token) =>
            await exceptions.WithdrawAsync(user, id, token).ConfigureAwait(false) ? Results.NoContent() : SignInApi.Fail(StatusCodes.Status404NotFound, "There is no such exception, or somebody ended it already."));
    }

    private static IResult Answer((int Status, string Reason)? refusal) => refusal is var (status, reason) ? SignInApi.Fail(status, reason) : Results.NoContent();
}
