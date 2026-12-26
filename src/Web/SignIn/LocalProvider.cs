using Microsoft.AspNetCore.Identity;
using Yextly.Vardhall.Web.Client.Contracts;
using Yextly.Vardhall.Web.Storage;

namespace Yextly.Vardhall.Web.SignIn;

/// <summary>Accounts with a password and the code of an authenticator app, kept by Vardhall itself.</summary>
internal sealed class LocalProvider : ISignInProvider
{
    public const string ProviderName = "local";

    private const int WrongAttempts = 5;
    private static readonly TimeSpan _lockTime = TimeSpan.FromMinutes(5);

    // One answer for everything, so nobody learns which accounts exist
    private const string Refused = "The user name, the password or the code is wrong, or the account is locked. After five wrong attempts it is locked for five minutes.";

    private static readonly Account _nobody = new() { UserName = "nobody" };
    private static readonly string _nobodyHash = new PasswordHasher<Account>().HashPassword(_nobody, SecretToken.Create());

    public string Name => ProviderName;

    public SignInChoice Describe(string address) => new(Name, "User name and password", SignInKind.Password, address);

    public void Map(RouteGroupBuilder group) => group.MapPost("", SignInAsync);

    public static string? NormalizeCode(string? code) => code?.Replace(" ", "", StringComparison.Ordinal).Trim() is { Length: > 0 and <= 10 } text ? text : null;

    private static async Task<IResult> SignInAsync(
        PasswordSignIn request, HttpContext context, VardhallDbContext database, UserManager<Account> accounts, SessionService sessions, AuditLog audit, SignInSettings settings, TimeProvider clock)
    {
        var (name, password) = (request.UserName?.Trim() ?? "", request.Password ?? "");
        if ((name.Length is 0 or > PasswordRules.MaximumLength) || (password.Length is 0 or > PasswordRules.MaximumLength))
        {
            return Refuse();
        }

        var transaction = await database.Database.BeginTransactionAsync(context.RequestAborted).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await database.LockAccountAsync(accounts.NormalizeName(name), context.RequestAborted).ConfigureAwait(false);
            var account = await accounts.FindByNameAsync(name).ConfigureAwait(false);

            // The password is always checked, because a fast answer would tell that there is no such account
            var isRight = false;
            if (account?.PasswordHash != null)
            {
                isRight = await accounts.CheckPasswordAsync(account, password).ConfigureAwait(false);
            }
            else
            {
                new PasswordHasher<Account>().VerifyHashedPassword(_nobody, _nobodyHash, password);
            }

            var problem = account == null ? "Sign-in refused, no account"
                : account.IsBlocked ? "Sign-in refused, blocked"
                : account.LockoutEnd > clock.GetUtcNow() ? "Sign-in refused, locked"
                : null;
            var needsSetUp = (account != null) && (account.HasGeneratedPassword || (settings.NeedsSecondFactor && !account.TwoFactorEnabled));
            var code = NormalizeCode(request.Code);

            if ((account != null) && (problem == null))
            {
                // An authenticator app that is set up is never replaced with the password alone, so its code is needed first
                if (!isRight || (account.TwoFactorEnabled && !await IsCodeRightAsync(accounts, account, code).ConfigureAwait(false)))
                {
                    problem = isRight ? "Sign-in refused, wrong code" : "Sign-in refused, wrong password";
                    CountWrongAttempt(account, clock.GetUtcNow());
                }
            }

            if (problem != null)
            {
                audit.Add(account?.UserName ?? AuditLog.Unknown, problem, provider: ProviderName);
                await database.SaveChangesAsync(context.RequestAborted).ConfigureAwait(false);
                await transaction.CommitAsync(context.RequestAborted).ConfigureAwait(false);
                return Refuse();
            }

            account!.AccessFailedCount = 0;
            if (needsSetUp)
            {
                await sessions.StartSetUpAsync(context, account, null).ConfigureAwait(false);
            }
            else
            {
                account.LastCode = code;
                await sessions.StartAsync(context, new ProvenIdentity(ProviderName, account.Id.ToString())).ConfigureAwait(false);
            }

            await transaction.CommitAsync(context.RequestAborted).ConfigureAwait(false);
            return Results.Ok(new SignInAnswer(needsSetUp ? SignInStep.SetUp : SignInStep.Done));
        }
    }

    // Not by Identity, because it does not use the clock of the host. The account is locked for this transaction, so no attempt is lost
    private static void CountWrongAttempt(Account account, DateTimeOffset now)
    {
        account.AccessFailedCount++;
        if (account.AccessFailedCount >= WrongAttempts)
        {
            account.AccessFailedCount = 0;
            account.LockoutEnd = now + _lockTime;
        }
    }

    private static async Task<bool> IsCodeRightAsync(UserManager<Account> accounts, Account account, string? code) =>
        (code != null) && (code != account.LastCode) && await accounts.VerifyTwoFactorTokenAsync(account, TokenOptions.DefaultAuthenticatorProvider, code).ConfigureAwait(false);

    private static IResult Refuse() => SignInApi.Fail(StatusCodes.Status401Unauthorized, Refused);
}
