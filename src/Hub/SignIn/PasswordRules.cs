using Microsoft.AspNetCore.Identity;
using Yextly.Vardhall.Hub.Storage;

namespace Yextly.Vardhall.Hub.SignIn;

/// <summary>Refuses long passwords that are easy to guess. The length itself is an option of Identity.</summary>
internal sealed class PasswordRules : IPasswordValidator<Account>
{
    public const int MinimumLength = 15;
    public const int MaximumLength = 200;
    public const int MinimumDifferentCharacters = 6;

    /// <summary>What OWASP recommends for PBKDF2 with HMAC-SHA512, which Identity uses.</summary>
    public const int HashRounds = 220_000;

    private static readonly string[] _known =
    [
        "password", "passwort", "qwerty", "qwertz", "azerty", "asdfgh", "zxcvbn", "123456", "654321", "abcdef", "letmein", "welcome", "iloveyou", "administrator", "admin", "vardhall",
    ];

    public Task<IdentityResult> ValidateAsync(UserManager<Account> manager, Account user, string? password)
    {
        ArgumentNullException.ThrowIfNull(user);

        // What is left when the parts that everybody tries first are taken out
        var rest = password ?? "";
        foreach (var part in _known.Append(user.UserName ?? "").Where(x => x.Length > 2).OrderByDescending(x => x.Length))
        {
            rest = rest.Replace(part, "", StringComparison.OrdinalIgnoreCase);
        }

        return Task.FromResult(rest.Distinct().Count() >= MinimumDifferentCharacters
            ? IdentityResult.Success
            : IdentityResult.Failed(new IdentityError { Code = "PasswordEasyToGuess", Description = "This password is easy to guess. Several words that do not belong together make a good one." }));
    }
}
