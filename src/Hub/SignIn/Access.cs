using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.SignIn;

/// <summary>Who may use an address. An address that names none of these is for readers.</summary>
internal static class Access
{
    public const string Person = nameof(Person);
    public const string Administrator = nameof(Administrator);
    public const string Decide = nameof(Decide);
    public const string SetUp = nameof(SetUp);
    public const string Upload = nameof(Upload);
    public const string Mark = nameof(Mark);
    public const string Retire = nameof(Retire);

    public const string KindClaim = "vardhall:kind";
    public const string PurposeClaim = "vardhall:purpose";

    public const string PersonKind = "person";
    public const string KeyKind = "key";
    public const string SetUpKind = "set-up";

    public static void Configure(AuthorizationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var reader = new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireAssertion(x => x.User.HasClaim(KindClaim, PersonKind) || (x.User.HasClaim(KindClaim, KeyKind) && x.User.HasClaim(PurposeClaim, nameof(KeyPurpose.Read))))
            .Build();
        options.DefaultPolicy = reader;
        options.FallbackPolicy = reader;

        options.AddPolicy(Person, x => x.RequireClaim(KindClaim, PersonKind));
        // Never a key, so a stolen one cannot create another
        options.AddPolicy(Administrator, x => x.RequireClaim(KindClaim, PersonKind).RequireRole(nameof(Role.Administrator)));
        // Never a key, because a person has to take responsibility
        options.AddPolicy(Decide, x => x.RequireClaim(KindClaim, PersonKind).RequireRole(nameof(Role.Editor), nameof(Role.Administrator)));
        // Only a key for exactly this. A person has no program that sends files
        options.AddPolicy(Upload, x => x.RequireClaim(KindClaim, KeyKind).RequireClaim(PurposeClaim, nameof(KeyPurpose.Upload)));
        options.AddPolicy(Mark, x => x.RequireClaim(KindClaim, KeyKind).RequireClaim(PurposeClaim, nameof(KeyPurpose.Mark)));
        // Apart from the others, so a pipeline that only reports cannot end anything
        options.AddPolicy(Retire, x => x.RequireClaim(KindClaim, KeyKind).RequireClaim(PurposeClaim, nameof(KeyPurpose.Retire)));
        options.AddPolicy(SetUp, x => x.RequireClaim(KindClaim, SetUpKind));
    }

    public static ClaimsPrincipal CreatePerson(Guid id, string name, Role role) => Create(PersonKind, new(ClaimTypes.NameIdentifier, id.ToString()), new(ClaimTypes.Name, name), new(ClaimTypes.Role, role.ToString()));

    public static ClaimsPrincipal CreateSetUp(Guid id) => Create(SetUpKind, new Claim(ClaimTypes.NameIdentifier, id.ToString()));

    public static ClaimsPrincipal CreateKey(string name, KeyPurpose purpose) => Create(KeyKind, new(ClaimTypes.Name, name), new(PurposeClaim, purpose.ToString()));

    /// <summary>The causes of a problem name plugins and their sources. Without a sign-in, the only reader is at this computer.</summary>
    public static bool MaySeeCauses(ClaimsPrincipal user, SignInSettings settings)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(settings);

        return !settings.IsOn || (user.HasClaim(KindClaim, PersonKind) && user.IsInRole(nameof(Role.Administrator)));
    }

    public static Guid GetAccountId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static ClaimsPrincipal Create(string kind, params Claim[] claims) => new(new ClaimsIdentity([new Claim(KindClaim, kind), .. claims], SessionHandler.Scheme));
}
