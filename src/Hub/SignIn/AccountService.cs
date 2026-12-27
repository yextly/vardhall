using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.SignIn;

internal sealed class AccountService(VardhallDbContext database, UserManager<Account> accounts, SessionService sessions, AuditLog audit, TimeProvider clock)
{
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromHours(24);
    public static readonly TimeSpan RecoveryLifetime = TimeSpan.FromMinutes(15);

    public const string LastAdministrator = "This is the last administrator who can sign in. Make another one first.";

    public async Task<IReadOnlyList<AccountInfo>> GetAllAsync(CancellationToken cancellationToken)
    {
        var links = (await database.UserLogins.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false)).ToLookup(x => x.UserId, x => x.LoginProvider);
        var all = await database.Users.AsNoTracking().OrderBy(x => x.NormalizedUserName).ToListAsync(cancellationToken).ConfigureAwait(false);

        return [.. all.Select(x => new AccountInfo
        {
            Id = x.Id,
            UserName = x.UserName!,
            Role = x.Role,
            IsBlocked = x.IsBlocked,
            IsSetUp = x.LastSignIn != null,
            LastSignIn = x.LastSignIn,
            Providers = [.. links[x.Id].Order(StringComparer.Ordinal)],
        })];
    }

    /// <summary>Adds an account that nobody can use until its personal link was opened.</summary>
    public async Task<(PersonalLinkInfo? Link, string? Problem)> CreateAsync(ClaimsPrincipal actor, AccountRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            var account = new Account { Id = Guid.CreateVersion7(), UserName = request.UserName?.Trim(), Role = request.Role, LastActivity = clock.GetUtcNow() };
            if (await AddAsync(account, null).ConfigureAwait(false) is { } problem)
            {
                return (null, problem);
            }

            var link = await AddLinkAsync(account, LinkLifetime, cancellationToken).ConfigureAwait(false);
            audit.Add(actor, $"Created an account, {request.Role}", account.UserName);
            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (link, null);
        }
    }

    /// <returns>Why it was refused. Null when it was not.</returns>
    public async Task<string?> AddAsync(Account account, string? password)
    {
        ArgumentNullException.ThrowIfNull(account);

        var result = password == null ? await accounts.CreateAsync(account).ConfigureAwait(false) : await accounts.CreateAsync(account, password).ConfigureAwait(false);
        if (result.Succeeded)
        {
            // A link like the ones of every other provider, so nothing else has to know that this one is special
            result = await accounts.AddLoginAsync(account, new UserLoginInfo(LocalProvider.ProviderName, account.Id.ToString(), null)).ConfigureAwait(false);
        }

        return result.Succeeded ? null : string.Join(' ', result.Errors.Select(x => x.Description));
    }

    /// <summary>Lets a person choose a new password and authenticator app. The old password ends at once.</summary>
    public async Task<PersonalLinkInfo?> CreateLinkAsync(ClaimsPrincipal actor, Guid id, CancellationToken cancellationToken)
    {
        var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await database.LockAccountsAsync(cancellationToken).ConfigureAwait(false);
            var name = await database.Users.Where(x => x.Id == id).Select(x => x.NormalizedUserName).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (name == null)
            {
                return null;
            }

            // Read after the lock, because a sign-in can change the account until then
            await database.LockAccountAsync(name, cancellationToken).ConfigureAwait(false);
            var account = await database.Users.SingleAsync(x => x.Id == id, cancellationToken).ConfigureAwait(false);
            RemovePassword(account);
            // Without the own session, the page could not show the link. It ends when the link is used
            if (Access.GetAccountId(actor) != id)
            {
                await sessions.EndAllAsync(id, cancellationToken).ConfigureAwait(false);
            }

            var link = await AddLinkAsync(account, LinkLifetime, cancellationToken).ConfigureAwait(false);
            audit.Add(actor, "Created a personal link", account.UserName);
            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return link;
        }
    }

    /// <summary>The way back in when no administrator can sign in. It needs access to the container.</summary>
    /// <remarks>It also unblocks the account, so whoever has the old password or a session must be out before that.</remarks>
    public async Task<PersonalLinkInfo?> RecoverAsync(string name, CancellationToken cancellationToken)
    {
        var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await database.LockAccountsAsync(cancellationToken).ConfigureAwait(false);
            // A sign-in that has just checked the old password ends first, so its session is deleted too
            await database.LockAccountAsync(accounts.NormalizeName(name), cancellationToken).ConfigureAwait(false);
            var account = await accounts.FindByNameAsync(name).ConfigureAwait(false);
            if (account?.Role != Role.Administrator)
            {
                return null;
            }

            RemovePassword(account);
            account.IsBlocked = false;
            await sessions.EndAllAsync(account.Id, cancellationToken).ConfigureAwait(false);
            var link = await AddLinkAsync(account, RecoveryLifetime, cancellationToken).ConfigureAwait(false);
            audit.Add(AuditLog.System, "Created a recovery link in the container", account.UserName);
            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return link;
        }
    }

    /// <returns>Why it was refused. Null when it was not.</returns>
    public async Task<(bool IsFound, string? Problem)> ChangeAsync(ClaimsPrincipal actor, Guid id, AccountChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await database.LockAccountsAsync(cancellationToken).ConfigureAwait(false);
            var account = await database.Users.SingleOrDefaultAsync(x => x.Id == id, cancellationToken).ConfigureAwait(false);
            if (account == null)
            {
                return (false, null);
            }

            var (role, isBlocked) = (change.Role ?? account.Role, change.IsBlocked ?? account.IsBlocked);
            if ((isBlocked || (role != Role.Administrator)) && await IsLastAdministratorAsync(account, cancellationToken).ConfigureAwait(false))
            {
                return (true, LastAdministrator);
            }

            if (role != account.Role)
            {
                audit.Add(actor, $"Changed the role from {account.Role} to {role}", account.UserName);
                account.Role = role;
            }

            if (isBlocked != account.IsBlocked)
            {
                audit.Add(actor, isBlocked ? "Blocked an account" : "Unblocked an account", account.UserName);
                account.IsBlocked = isBlocked;
                account.LastActivity = clock.GetUtcNow();
                await sessions.EndAllAsync(id, cancellationToken).ConfigureAwait(false);
                await database.PersonalLinks.Where(x => x.AccountId == id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            }

            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (true, null);
        }
    }

    private void RemovePassword(Account account)
    {
        account.PasswordHash = null;
        // Nobody can sign in with it until the link is used, so it does not count as an administrator that is left
        account.LastSignIn = null;
        account.LastActivity = clock.GetUtcNow();
    }

    // One that never signed in does not count, because it is not certain that somebody can
    private async Task<bool> IsLastAdministratorAsync(Account account, CancellationToken cancellationToken) =>
        account is { Role: Role.Administrator, IsBlocked: false }
        && !await database.Users.AnyAsync(x => (x.Id != account.Id) && (x.Role == Role.Administrator) && !x.IsBlocked && (x.LastSignIn != null), cancellationToken).ConfigureAwait(false);

    /// <summary>Replaces the earlier links, so only the newest one works. The caller has the lock on the accounts, or the account is new.</summary>
    private async Task<PersonalLinkInfo> AddLinkAsync(Account account, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        await database.PersonalLinks.Where(x => x.AccountId == account.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        var token = SecretToken.Create();
        var expiresAt = clock.GetUtcNow() + lifetime;
        database.PersonalLinks.Add(new PersonalLink { Id = Guid.CreateVersion7(), TokenHash = SecretToken.Hash(token)!, AccountId = account.Id, ExpiresAt = expiresAt });

        // Behind the #, so browsers send it to no server, and no log has it
        return new PersonalLinkInfo($"link#{token}", expiresAt);
    }
}
