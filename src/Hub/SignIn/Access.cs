using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.SignIn;

/// <summary>Who may use an address. Each one names a permission or one of the policies here, and one that names nothing is refused.</summary>
internal static class Access
{
    /// <summary>For what every reader needs, such as the limits in the texts of the pages.</summary>
    public const string Reader = nameof(Reader);
    public const string Person = nameof(Person);
    public const string SetUp = nameof(SetUp);

    public const string KindClaim = "vardhall:kind";
    public const string PermissionClaim = "vardhall:permission";

    public const string PersonKind = "person";
    public const string KeyKind = "key";
    public const string SetUpKind = "set-up";

    private static readonly string[] _reading = [Permissions.RisksRead, Permissions.InventoryRead, Permissions.RulesRead, Permissions.LimitsRead, Permissions.PluginsRead];
    private static readonly string[] _editing = [.. _reading, Permissions.DecisionsWrite, Permissions.ExceptionsWrite, Permissions.RulesWrite];
    private static readonly string[] _administration =
    [
        .. _editing,
        Permissions.RulesActivate,
        Permissions.LimitsWrite,
        Permissions.ExpiryWrite,
        Permissions.PluginsDetails,
        Permissions.AccountsManage,
        Permissions.KeysManage,
        Permissions.AuditRead,
    ];

    public static void Configure(AuthorizationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // A new address without a permission works for nobody, so it cannot be forgotten
        options.DefaultPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireAssertion(_ => false).Build();
        options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireAssertion(MayLearnThatNothingIsThere).Build();

        options.AddPolicy(Reader, x => x.RequireClaim(PermissionClaim, _reading));
        options.AddPolicy(Person, x => x.RequireClaim(KindClaim, PersonKind));
        options.AddPolicy(SetUp, x => x.RequireClaim(KindClaim, SetUpKind));
        foreach (var permission in Enum.GetValues<Role>().SelectMany(GetPermissions).Concat(Enum.GetValues<KeyPurpose>().SelectMany(GetPermissions)).Distinct())
        {
            options.AddPolicy(permission, x => x.RequireClaim(PermissionClaim, permission));
        }
    }

    /// <summary>The only place that says what a role may do.</summary>
    public static IReadOnlyList<string> GetPermissions(Role role) => role switch
    {
        Role.Viewer => _reading,
        Role.Editor => _editing,
        Role.Administrator => _administration,
        _ => [],
    };

    /// <summary>The only place that says what a key may do. It never decides anything or manages keys, because a person has to take responsibility, and a stolen key must not create another.</summary>
    public static IReadOnlyList<string> GetPermissions(KeyPurpose purpose) => purpose switch
    {
        KeyPurpose.Upload => [Permissions.SbomsUpload],
        KeyPurpose.Read => _reading,
        KeyPurpose.Mark => [Permissions.LinksWrite],
        KeyPurpose.Retire => [Permissions.BuildsRetire],
        _ => [],
    };

    public static bool May(ClaimsPrincipal user, string permission)
    {
        ArgumentNullException.ThrowIfNull(user);

        return user.HasClaim(PermissionClaim, permission);
    }

    public static ClaimsPrincipal CreatePerson(Guid id, string name, Role role) =>
        Create(PersonKind, GetPermissions(role), new(ClaimTypes.NameIdentifier, id.ToString()), new(ClaimTypes.Name, name));

    public static ClaimsPrincipal CreateSetUp(Guid id) => Create(SetUpKind, [], new Claim(ClaimTypes.NameIdentifier, id.ToString()));

    public static ClaimsPrincipal CreateKey(string name, KeyPurpose purpose) => Create(KeyKind, GetPermissions(purpose), new Claim(ClaimTypes.Name, name));

    /// <summary>The causes of a problem name plugins and their sources. Without a sign-in, the only reader is at this computer.</summary>
    public static bool MaySeeCauses(ClaimsPrincipal user, SignInSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return !settings.IsOn || May(user, Permissions.PluginsDetails);
    }

    public static Guid GetAccountId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    // The fallback also counts for a file that does not exist and for a wrong method. Readers get 404 or 405 for those, as for every other mistake
    private static bool MayLearnThatNothingIsThere(AuthorizationHandlerContext context) =>
        context.Resource is HttpContext http && http.GetEndpoint() is not RouteEndpoint && _reading.Any(x => May(context.User, x));

    private static ClaimsPrincipal Create(string kind, IEnumerable<string> permissions, params Claim[] claims) =>
        new(new ClaimsIdentity([new Claim(KindClaim, kind), .. claims, .. permissions.Select(x => new Claim(PermissionClaim, x))], SessionHandler.Scheme));
}
