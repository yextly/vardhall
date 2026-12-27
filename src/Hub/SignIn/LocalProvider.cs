using Microsoft.AspNetCore.Identity;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.SignIn;

/// <summary>Accounts with a password and the code of an authenticator app, kept by Vardhall itself.</summary>
internal sealed class LocalProvider(IPasswordHasher<Account> hasher) : ISignInProvider
{
    public const string ProviderName = "local";

    private const int WrongAttempts = 5;
    private const int MaximumDoublings = 6;
    private static readonly TimeSpan _lockTime = TimeSpan.FromMinutes(5);

    // One answer for everything, so nobody learns which accounts exist
    private const string Refused = "The user name, the password or the code is wrong, or the account is locked. After five wrong attempts it is locked for five minutes or longer.";

    private static readonly Account _nobody = new() { UserName = "nobody" };

    // From the same hasher as the real ones, so that checking it takes as long
    private readonly string _nobodyHash = hasher.HashPassword(_nobody, SecretToken.Create());

    public string Name => ProviderName;

    public SignInChoice Describe(string address) => new(Name, "User name and password", SignInKind.Password, address);

    public void Map(RouteGroupBuilder group) => group.MapPost("", SignInAsync);

    private async Task<IResult> SignInAsync(
        PasswordSignIn request, HttpContext context, VardhallDbContext database, UserManager<Account> accounts, SessionService sessions, AuditLog audit, SignInSettings settings, TimeProvider clock)
    {
        var (name, password) = (request.UserName?.Trim() ?? "", request.Password ?? "");
        // No account has such a name, and PostgreSQL does not take every character
        if ((name.Length is 0 or > PasswordRules.MaximumLength) || name.Any(char.IsControl) || (password.Length is 0 or > PasswordRules.MaximumLength))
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
                hasher.VerifyHashedPassword(_nobody, _nobodyHash, password);
            }

            var problem = account == null ? "Sign-in refused, no account"
                : account.IsBlocked ? "Sign-in refused, blocked"
                : account.LockoutEnd > clock.GetUtcNow() ? "Sign-in refused, locked"
                : null;
            var needsSetUp = (account != null) && (account.HasGeneratedPassword || (settings.NeedsSecondFactor && !account.TwoFactorEnabled));
            // Always read, because an answer that takes one question to the database more or less would tell something
            var key = await accounts.GetAuthenticatorKeyAsync(account ?? _nobody).ConfigureAwait(false);
            var step = isRight && account is { TwoFactorEnabled: true } ? AuthenticatorCode.FindStep(key, request.Code, clock.GetUtcNow(), account.LastCodeStep) : null;

            if ((account != null) && (problem == null))
            {
                // An authenticator app that is set up is never replaced with the password alone, so its code is needed first
                if (!isRight || (account.TwoFactorEnabled && (step == null)))
                {
                    problem = isRight ? "Sign-in refused, wrong code" : "Sign-in refused, wrong password";
                    CountWrongAttempt(account, isRight, clock.GetUtcNow());
                }
            }

            if (problem != null)
            {
                audit.AddRefusedSignIn(context, account, problem, ProviderName);
                await database.SaveChangesAsync(context.RequestAborted).ConfigureAwait(false);
                await transaction.CommitAsync(context.RequestAborted).ConfigureAwait(false);
                return Refuse();
            }

            (account!.AccessFailedCount, account.WrongCodes) = (0, 0);
            if (needsSetUp)
            {
                await sessions.StartSetUpAsync(context, account, null).ConfigureAwait(false);
            }
            else
            {
                account.LastCodeStep = step ?? account.LastCodeStep;
                await sessions.StartAsync(context, new ProvenIdentity(ProviderName, account.Id.ToString())).ConfigureAwait(false);
            }

            await transaction.CommitAsync(context.RequestAborted).ConfigureAwait(false);
            return Results.Ok(new SignInAnswer(needsSetUp ? SignInStep.SetUp : SignInStep.Done));
        }
    }

    // Not by Identity, because it does not use the clock of the host. The account is locked for this transaction, so no attempt is lost
    private static void CountWrongAttempt(Account account, bool isPasswordRight, DateTimeOffset now)
    {
        account.AccessFailedCount++;
        account.WrongCodes += isPasswordRight ? 1 : 0;
        if (account.AccessFailedCount >= WrongAttempts)
        {
            // Every lock doubles while somebody guesses codes. Wrong passwords alone never make it longer, because anybody can type those.
            // After each lock the number is a multiple of five, so a rest says that there was a wrong code since the last one
            var hasWrongCode = isPasswordRight || (account.WrongCodes % WrongAttempts != 0);
            account.WrongCodes = (account.WrongCodes + WrongAttempts - 1) / WrongAttempts * WrongAttempts;
            var doublings = hasWrongCode ? Math.Clamp((account.WrongCodes / WrongAttempts) - 1, 0, MaximumDoublings) : 0;
            account.AccessFailedCount = 0;
            account.LockoutEnd = now + (_lockTime * (1 << doublings));
        }
    }

    private static IResult Refuse() => SignInApi.Fail(StatusCodes.Status401Unauthorized, Refused);
}
