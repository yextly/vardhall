using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.SignIn;

/// <summary>Where a person chooses a password and an authenticator app: the first time, and after losing one of them.</summary>
internal sealed class SetUpService(VardhallDbContext database, UserManager<Account> accounts, SessionService sessions, AuditLog audit, SignInSettings settings, TimeProvider clock)
{
    // Where Identity keeps the key of an authenticator app, and reads it to check a code
    private const string KeyProvider = "[AspNetUserStore]";
    private const string KeyName = "AuthenticatorKey";

    private const string Issuer = "Vardhall";

    /// <returns>False when the link was used, is too old or never existed.</returns>
    public async Task<bool> OpenLinkAsync(HttpContext context, string? token)
    {
        // What cannot be a link is not worth an entry
        if (SecretToken.Hash(token) is not { } hash)
        {
            return false;
        }

        var now = clock.GetUtcNow();
        var link = await database.PersonalLinks.Include(x => x.Account)
            .SingleOrDefaultAsync(x => (x.TokenHash == hash) && (x.ExpiresAt > now) && !x.Account.IsBlocked, context.RequestAborted)
            .ConfigureAwait(false);
        if (link == null)
        {
            audit.Add(AuditLog.Unknown, "Personal link refused");
            await database.SaveChangesAsync(context.RequestAborted).ConfigureAwait(false);
            return false;
        }

        await sessions.StartSetUpAsync(context, link.Account, link).ConfigureAwait(false);
        return true;
    }

    public async Task<SetUpInfo?> DescribeAsync(HttpContext context)
    {
        if (await FindSessionAsync(context).ConfigureAwait(false) is not { } session)
        {
            return null;
        }

        var name = UrlEncoder.Default.Encode(session.Account.UserName!);
        return new SetUpInfo(session.Account.UserName!, session.NewAuthenticatorKey!, $"otpauth://totp/{Issuer}:{name}?secret={session.NewAuthenticatorKey}&issuer={Issuer}&digits=6", settings.NeedsSecondFactor);
    }

    /// <returns>Why it was refused. Null when the person is signed in now.</returns>
    public async Task<string?> CompleteAsync(HttpContext context, SetUpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var transaction = await database.Database.BeginTransactionAsync(context.RequestAborted).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await database.LockAccountsAsync(context.RequestAborted).ConfigureAwait(false);
            if (await FindSessionAsync(context).ConfigureAwait(false) is not { } session)
            {
                return "This page was open for too long, or was used already. Start again.";
            }

            var account = session.Account;
            var password = request.Password ?? "";
            if (password.Length > PasswordRules.MaximumLength)
            {
                return $"A password can have {PasswordRules.MaximumLength} characters at most.";
            }

            if ((account.PasswordHash != null) && await accounts.CheckPasswordAsync(account, password).ConfigureAwait(false))
            {
                return "Choose a password that you did not have before.";
            }

            // Every change below is undone when one of them is refused
            await accounts.RemovePasswordAsync(account).ConfigureAwait(false);
            var result = await accounts.AddPasswordAsync(account, password).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                return string.Join(' ', result.Errors.Select(x => x.Description));
            }

            // The key is new, so none of its codes was used before
            var step = AuthenticatorCode.FindStep(session.NewAuthenticatorKey, request.Code, clock.GetUtcNow(), null);
            if (step != null)
            {
                await accounts.SetAuthenticationTokenAsync(account, KeyProvider, KeyName, session.NewAuthenticatorKey!).ConfigureAwait(false);
            }
            else if (settings.NeedsSecondFactor || !string.IsNullOrWhiteSpace(request.Code))
            {
                return "This code is wrong. Type the one that the app shows now, and check the clock of your device.";
            }

            account.TwoFactorEnabled = step != null;
            account.LastCodeStep = step;
            account.HasGeneratedPassword = false;
            (account.AccessFailedCount, account.WrongCodes) = (0, 0);
            account.LockoutEnd = null;
            audit.Add(account.UserName!, step != null ? "Chose a password and an authenticator app" : "Chose a password", provider: LocalProvider.ProviderName);
            await accounts.UpdateAsync(account).ConfigureAwait(false);

            // Whoever had the old password or another link is out
            await database.PersonalLinks.Where(x => x.AccountId == account.Id).ExecuteDeleteAsync(context.RequestAborted).ConfigureAwait(false);
            await sessions.EndAllAsync(account.Id, context.RequestAborted).ConfigureAwait(false);
            await sessions.StartAsync(context, new ProvenIdentity(LocalProvider.ProviderName, account.Id.ToString())).ConfigureAwait(false);
            await transaction.CommitAsync(context.RequestAborted).ConfigureAwait(false);
            return null;
        }
    }

    private async Task<Session?> FindSessionAsync(HttpContext context)
    {
        var hash = SecretToken.Hash(context.Request.Cookies[SessionService.CookieName]);
        var now = clock.GetUtcNow();

        var session = await database.Sessions.Include(x => x.Account)
            .SingleOrDefaultAsync(x => (x.TokenHash == hash) && (x.ExpiresAt > now) && (x.NewAuthenticatorKey != null) && !x.Account.IsBlocked, context.RequestAborted)
            .ConfigureAwait(false);

        // Without its link, the set-up is for an account that has no authenticator app yet
        var isOpen = (session != null) && (session.LinkId == null
            ? !session.Account.TwoFactorEnabled
            : await database.PersonalLinks.AnyAsync(x => x.Id == session.LinkId, context.RequestAborted).ConfigureAwait(false));
        return isOpen ? session : null;
    }
}
