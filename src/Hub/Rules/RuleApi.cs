using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Yextly.Vardhall.Hub.Decisions;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Views;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>What the page asks to change rules.</summary>
internal static class RuleApi
{
    private static readonly (int, string)? _notUnderstood = (StatusCodes.Status400BadRequest, "The rule says something that this version of Vardhall does not know, or says it twice.");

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
            .RequireAuthorization(Permissions.RulesWrite);

        var group = api.MapGroup("/rules/own").RequireAuthorization(Permissions.RulesWrite);
        group.MapPost("", async (HttpRequest request, ClaimsPrincipal user, OwnRuleService rules, CancellationToken token) =>
            Answer(await RuleJson.ReadRequestAsync(request, token).ConfigureAwait(false) is { } rule ? await rules.CreateAsync(user, rule, token).ConfigureAwait(false) : _notUnderstood));
        group.MapPut("/{id:guid}", async (Guid id, HttpRequest request, ClaimsPrincipal user, OwnRuleService rules, CancellationToken token) =>
            Answer(await RuleJson.ReadRequestAsync(request, token).ConfigureAwait(false) is { } rule ? await rules.ChangeAsync(user, id, rule, token).ConfigureAwait(false) : _notUnderstood));
        group.MapPut("/{id:guid}/mode", async (Guid id, OwnRuleChange change, ClaimsPrincipal user, OwnRuleService rules, CancellationToken token) =>
            Answer(await rules.ChangeAsync(user, id, change, token).ConfigureAwait(false)));
        group.MapDelete("/{id:guid}", async (Guid id, uint? version, ClaimsPrincipal user, OwnRuleService rules, CancellationToken token) =>
            Answer(await rules.DeleteAsync(user, id, version, token).ConfigureAwait(false)));
        group.MapPost("/file", async (HttpRequest request, ClaimsPrincipal user, RuleFileService files, CancellationToken token) =>
        {
            try
            {
                var (done, refusal) = await files.ImportAsync(user, request.Body, token).ConfigureAwait(false);
                return refusal == null ? Results.Ok(done) : SignInApi.Fail(StatusCodes.Status400BadRequest, refusal);
            }
            catch (RuleFileException ex)
            {
                return SignInApi.Fail(StatusCodes.Status400BadRequest, ex.Message);
            }
        }).WithMetadata(new RequestSizeLimitAttribute(RuleFileReader.MaximumSize));
        // Whoever can read the rules can have them as a file
        api.MapGet("/rules/own/file", async (RuleFileService files, CancellationToken token) =>
            Results.File(await files.ExportAsync(token).ConfigureAwait(false), "application/json", "vardhall-rules.json"))
            .RequireAuthorization(Permissions.RulesRead);
        group.MapPost("/preview", async (HttpRequest request, ClaimsPrincipal user, DecisionReader reader, RequestLimits limits, CancellationToken token) =>
        {
            if (await RuleJson.ReadScopeAsync(request, token).ConfigureAwait(false) is not { } scope)
            {
                return Answer(_notUnderstood);
            }

            if (RuleChecks.Find(scope, reader.Today, (await limits.GetAsync(token).ConfigureAwait(false)).UrgentPercent) is [var problem, ..])
            {
                return SignInApi.Fail(StatusCodes.Status400BadRequest, problem.Reason);
            }

            try
            {
                return Results.Ok(OwnRuleView.Count(await reader.GetForRulesAsync(token).ConfigureAwait(false), scope));
            }
            catch (PluginFailureException ex)
            {
                return Api.Hide(Api.FailUnavailable(ex), user, settings) as IResult;
            }
        });

        static IResult Answer((int Status, string Reason)? refusal) => refusal is var (status, reason) ? SignInApi.Fail(status, reason) : Results.NoContent();
    }
}
