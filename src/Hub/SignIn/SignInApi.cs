using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.SignIn;

/// <summary>What the pages ask to let people in, and to manage who may get in.</summary>
internal static class SignInApi
{
    /// <summary>Other web sites cannot add a header to a request without asking first, and the answer is always no.</summary>
    public const string RequestHeader = "X-Vardhall-Request";

    private const string SignInPath = "sign-in";
    private const int AuditPageSize = 100;

    public static void Map(RouteGroupBuilder api, SignInSettings settings, IEnumerable<ISignInProvider> known)
    {
        ArgumentNullException.ThrowIfNull(settings);

        api.MapGet("/session", (ClaimsPrincipal user, HttpContext context) => GetSessionAsync(user, context, settings)).RequireAuthorization(Access.Person);
        if (!settings.IsOn)
        {
            return;
        }

        var open = api.MapGroup($"/{SignInPath}").AllowAnonymous();
        var choices = new List<SignInChoice>();
        foreach (var name in settings.Providers)
        {
            var provider = known.SingleOrDefault(x => x.Name == name) ?? throw new WebHostException($"--{SignInSettings.ProvidersOption} names \"{name}\", which is no way to sign in here. Known: {string.Join(", ", known.Select(x => x.Name))}.");
            choices.Add(provider.Describe($"{SignInPath}/{name}"));
            var group = open.MapGroup($"/{name}");
            SignInLimits.Apply(group);
            provider.Map(group);
        }

        open.MapGet("", () => Results.Ok<IReadOnlyList<SignInChoice>>(choices));
        SignInLimits.Apply(api.MapPost("/link", async (LinkUse request, HttpContext context, SetUpService setUp) => await setUp.OpenLinkAsync(context, request.Token).ConfigureAwait(false)
            ? Results.Ok(new SignInAnswer(SignInStep.SetUp))
            : Fail(StatusCodes.Status401Unauthorized, "This link was used already, or is too old. Ask an administrator for another one.")).AllowAnonymous());
        api.MapDelete("/session", async (HttpContext context, SessionService sessions) =>
        {
            await sessions.EndAsync(context).ConfigureAwait(false);
            return Results.NoContent();
        }).RequireAuthorization(Access.Person);

        var setUpGroup = api.MapGroup("/set-up").RequireAuthorization(Access.SetUp);
        setUpGroup.MapGet("", async (HttpContext context, SetUpService setUp) => await setUp.DescribeAsync(context).ConfigureAwait(false) is { } info
            ? Results.Ok(info)
            : Fail(StatusCodes.Status401Unauthorized, "This page was open for too long, or was used already. Start again."));
        SignInLimits.Apply(setUpGroup.MapPost("", async (SetUpRequest request, HttpContext context, SetUpService setUp) => await setUp.CompleteAsync(context, request).ConfigureAwait(false) is { } problem
            ? Fail(StatusCodes.Status400BadRequest, problem)
            : Results.Ok(new SignInAnswer(SignInStep.Done))));

        MapAdministration(api, settings);
    }

    public static IResult Fail(int status, string reason, IReadOnlyList<string>? details = null) => Results.Json(new Failure(reason, details), ApiJsonContext.Default.Failure, statusCode: status);

    private static void MapAdministration(RouteGroupBuilder api, SignInSettings settings)
    {
        var accountGroup = api.MapGroup("/accounts").RequireAuthorization(Permissions.AccountsManage);
        accountGroup.MapGet("", async (AccountService accounts, CancellationToken token) => Results.Ok(await accounts.GetAllAsync(token).ConfigureAwait(false)));
        accountGroup.MapPost("", async (AccountRequest request, ClaimsPrincipal user, AccountService accounts, CancellationToken token) =>
        {
            var (link, problem) = await accounts.CreateAsync(user, request, token).ConfigureAwait(false);
            return link != null ? Results.Ok(link) : Fail(StatusCodes.Status400BadRequest, problem!);
        });
        accountGroup.MapPatch("/{id:guid}", async (Guid id, AccountChange change, ClaimsPrincipal user, AccountService accounts, CancellationToken token) =>
        {
            var (isFound, problem) = await accounts.ChangeAsync(user, id, change, token).ConfigureAwait(false);
            return !isFound ? NotFound() : problem == null ? Results.NoContent() : Fail(StatusCodes.Status409Conflict, problem);
        });
        accountGroup.MapPost("/{id:guid}/link", async (Guid id, ClaimsPrincipal user, AccountService accounts, CancellationToken token) =>
            await accounts.CreateLinkAsync(user, id, token).ConfigureAwait(false) is { } link ? Results.Ok(link) : NotFound());

        var keyGroup = api.MapGroup("/keys").RequireAuthorization(Permissions.KeysManage);
        keyGroup.MapGet("", async (KeyService keys, CancellationToken token) => Results.Ok(await keys.GetAllAsync(token).ConfigureAwait(false)));
        keyGroup.MapPost("", async (KeyRequest request, ClaimsPrincipal user, KeyService keys, CancellationToken token) =>
        {
            var (key, problem) = await keys.CreateAsync(user, request, token).ConfigureAwait(false);
            return key != null ? Results.Ok(key) : Fail(StatusCodes.Status400BadRequest, problem!);
        });
        keyGroup.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal user, KeyService keys, CancellationToken token) =>
            await keys.RevokeAsync(user, id, token).ConfigureAwait(false) ? Results.NoContent() : NotFound());

        api.MapGet("/audit", async (long? before, VardhallDbContext database, CancellationToken token) =>
        {
            var entries = await database.AuditEntries.AsNoTracking()
                .Where(x => (before == null) || (x.Id < before))
                .OrderByDescending(x => x.Id)
                .Take(AuditPageSize + 1)
                .Select(x => new AuditLine { Id = x.Id, Time = x.Time, Actor = x.Actor, Action = x.Action, Subject = x.Subject, Before = x.Before, After = x.After, Provider = x.Provider, Address = x.Address })
                .ToListAsync(token)
                .ConfigureAwait(false);
            return Results.Ok(new AuditPage([.. entries.Take(AuditPageSize)], settings.AuditDays, entries.Count > AuditPageSize));
        }).RequireAuthorization(Permissions.AuditRead);
    }

    private static async Task<IResult> GetSessionAsync(ClaimsPrincipal user, HttpContext context, SignInSettings settings)
    {
        DateTimeOffset? expiresAt = null;
        if (settings.IsOn)
        {
            var hash = SecretToken.Hash(context.Request.Cookies[SessionService.CookieName]);
            expiresAt = await context.RequestServices.GetRequiredService<VardhallDbContext>().Sessions.Where(x => x.TokenHash == hash).Select(x => (DateTimeOffset?)x.ExpiresAt).SingleOrDefaultAsync(context.RequestAborted).ConfigureAwait(false);
        }

        return Results.Ok(new SessionInfo(user.Identity!.Name!, expiresAt, settings.IsOn) { Permissions = [.. user.FindAll(Access.PermissionClaim).Select(x => x.Value)] });
    }

    private static IResult NotFound() => Fail(StatusCodes.Status404NotFound, "There is no such entry.");
}
