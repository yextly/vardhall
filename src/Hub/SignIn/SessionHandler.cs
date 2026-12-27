using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.SignIn;

/// <summary>Recognizes a person by the cookie, and a pipeline by its key.</summary>
internal sealed class SessionHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, VardhallDbContext database, SignInSettings settings, TimeProvider clock)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public new const string Scheme = "Vardhall";

    private const string KeyScheme = "Bearer ";

    // Often enough to see that a key is still needed, without a write for every request
    private static readonly TimeSpan _usePrecision = TimeSpan.FromMinutes(5);

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // With a key, the cookie does not count. Otherwise it would depend on the order which of the two was meant
        var header = Request.Headers.Authorization.ToString();
        var user = header.Length > 0 ? await FindKeyAsync(header).ConfigureAwait(false) : await FindPersonAsync().ConfigureAwait(false);
        return user == null ? AuthenticateResult.NoResult() : AuthenticateResult.Success(new AuthenticationTicket(user, Scheme));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties) => WriteAsync(StatusCodes.Status401Unauthorized, "Sign in first.");

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) => WriteAsync(StatusCodes.Status403Forbidden, "You are not allowed to do this.");

    private Task WriteAsync(int status, string reason)
    {
        Response.StatusCode = status;
        Response.Headers.CacheControl = "no-store";
        return Response.WriteAsJsonAsync(new Failure(reason), ApiJsonContext.Default.Failure, cancellationToken: Context.RequestAborted);
    }

    private async Task<ClaimsPrincipal?> FindPersonAsync()
    {
        if (SecretToken.Hash(Request.Cookies[SessionService.CookieName]) is not { } hash)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        // A session that a password alone opened in test mode ends together with the test mode. Other providers ask for a second factor themselves
        var isPasswordEnough = !settings.NeedsSecondFactor;
        var session = await database.Sessions.AsNoTracking()
            .Where(x => (x.TokenHash == hash) && (x.ExpiresAt > now) && !x.Account.IsBlocked)
            .Where(x => isPasswordEnough || (x.NewAuthenticatorKey != null) || (x.Provider != LocalProvider.ProviderName) || x.Account.TwoFactorEnabled)
            .Select(x => new { x.AccountId, x.Account.UserName, x.Account.Role, IsSetUp = x.NewAuthenticatorKey != null })
            .SingleOrDefaultAsync(Context.RequestAborted)
            .ConfigureAwait(false);

        return session == null ? null
            : session.IsSetUp ? Access.CreateSetUp(session.AccountId)
            : Access.CreatePerson(session.AccountId, session.UserName!, session.Role);
    }

    private async Task<ClaimsPrincipal?> FindKeyAsync(string header)
    {
        if (!header.StartsWith(KeyScheme + KeyService.Prefix, StringComparison.Ordinal) || (SecretToken.Hash(header[(KeyScheme.Length + KeyService.Prefix.Length)..]) is not { } hash))
        {
            return null;
        }

        var now = clock.GetUtcNow();
        var key = await database.Keys.AsNoTracking()
            .SingleOrDefaultAsync(x => (x.TokenHash == hash) && (x.ExpiresAt > now) && (x.RevokedAt == null), Context.RequestAborted)
            .ConfigureAwait(false);
        if (key == null)
        {
            return null;
        }

        if ((key.LastUsedAt == null) || (now - key.LastUsedAt > _usePrecision))
        {
            await database.Keys.Where(x => x.Id == key.Id).ExecuteUpdateAsync(x => x.SetProperty(k => k.LastUsedAt, now), Context.RequestAborted).ConfigureAwait(false);
        }

        return Access.CreateKey(key.Name, key.Purpose);
    }
}
