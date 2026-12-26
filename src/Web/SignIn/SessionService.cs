using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Web.Storage;

namespace Yextly.Vardhall.Web.SignIn;

/// <summary>The one place where a person gets in, whatever the provider.</summary>
internal sealed class SessionService(VardhallDbContext database, UserManager<Account> accounts, AuditLog audit, TimeProvider clock)
{
    // The prefix makes browsers refuse it from another host, and without encryption
    public const string CookieName = "__Host-vardhall";

    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(8);
    public static readonly TimeSpan SetUpLifetime = TimeSpan.FromMinutes(15);

    /// <returns>False when nobody has this identity here, or the account is blocked. No account is ever created.</returns>
    public async Task<bool> StartAsync(HttpContext context, ProvenIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);

        var account = await accounts.FindByLoginAsync(identity.Provider, identity.Subject).ConfigureAwait(false);
        if (account is not { IsBlocked: false })
        {
            audit.Add(account?.UserName ?? AuditLog.Unknown, account == null ? "Sign-in refused, no account" : "Sign-in refused, blocked", provider: identity.Provider);
            await database.SaveChangesAsync(context.RequestAborted).ConfigureAwait(false);
            return false;
        }

        var now = clock.GetUtcNow();
        (account.LastSignIn, account.LastActivity) = (now, now);
        audit.Add(account.UserName!, "Signed in", provider: identity.Provider);
        await AddAsync(context, account, identity.Provider, now + Lifetime).ConfigureAwait(false);
        return true;
    }

    /// <summary>Opens only the page where the person chooses a password and an authenticator app.</summary>
    public Task StartSetUpAsync(HttpContext context, Account account, PersonalLink? link) =>
        AddAsync(context, account, LocalProvider.ProviderName, clock.GetUtcNow() + SetUpLifetime, accounts.GenerateNewAuthenticatorKey(), link?.Id);

    public async Task EndAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (SecretToken.Hash(context.Request.Cookies[CookieName]) is { } hash)
        {
            audit.Add(context.User, "Signed out");
            await database.SaveChangesAsync(context.RequestAborted).ConfigureAwait(false);
            await database.Sessions.Where(x => x.TokenHash == hash).ExecuteDeleteAsync(context.RequestAborted).ConfigureAwait(false);
        }

        context.Response.Cookies.Delete(CookieName, CreateCookie(null));
    }

    public Task EndAllAsync(Guid account, CancellationToken cancellationToken) =>
        database.Sessions.Where(x => x.AccountId == account).ExecuteDeleteAsync(cancellationToken);

    private async Task AddAsync(HttpContext context, Account account, string provider, DateTimeOffset expiresAt, string? newKey = null, Guid? link = null)
    {
        var token = SecretToken.Create();
        database.Sessions.Add(new Session
        {
            TokenHash = SecretToken.Hash(token)!,
            AccountId = account.Id,
            Provider = provider,
            CreatedAt = clock.GetUtcNow(),
            ExpiresAt = expiresAt,
            NewAuthenticatorKey = newKey,
            LinkId = link,
        });
        await database.SaveChangesAsync(context.RequestAborted).ConfigureAwait(false);
        context.Response.Cookies.Append(CookieName, token, CreateCookie(expiresAt));
    }

    private static CookieOptions CreateCookie(DateTimeOffset? expiresAt) =>
        new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", IsEssential = true, Expires = expiresAt };
}
