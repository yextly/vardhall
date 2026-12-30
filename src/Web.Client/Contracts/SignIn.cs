namespace Yextly.Vardhall.Web.Client.Contracts;

public enum Role
{
    /// <summary>Reads everything.</summary>
    Viewer,

    /// <summary>Also decides about findings.</summary>
    Editor,

    /// <summary>Also manages accounts and keys.</summary>
    Administrator,
}

public enum KeyPurpose
{
    /// <summary>Sends SBOMs, and can do nothing else.</summary>
    Upload,

    /// <summary>Reads what the pages show.</summary>
    Read,

    /// <summary>Says which builds are in use, and can do nothing else.</summary>
    Mark,

    /// <summary>Ends builds and environments, and can do nothing else.</summary>
    Retire,
}

public enum SignInKind
{
    /// <summary>Asks for a user name, a password and a code on the page itself.</summary>
    Password,

    /// <summary>Continues at the address of the provider.</summary>
    Redirect,
}

public enum SignInStep
{
    Done,

    /// <summary>The person has to choose a password and an authenticator app first.</summary>
    SetUp,
}

/// <param name="Name">The name of the provider, as the links of the accounts have it.</param>
/// <param name="Label">For the reader.</param>
/// <param name="Kind">What the page has to do.</param>
/// <param name="Address">Where the page sends the answer, or where the browser continues.</param>
public sealed record SignInChoice(string Name, string Label, SignInKind Kind, string Address);

public sealed record PasswordSignIn(string? UserName, string? Password, string? Code);

public sealed record SignInAnswer(SignInStep Step);

public sealed record LinkUse(string? Token);

/// <param name="UserName">The account that is set up.</param>
/// <param name="Key">For an authenticator app where it is typed by hand.</param>
/// <param name="Address">Opens an authenticator app on the same device.</param>
/// <param name="NeedsCode">False only in a test installation.</param>
public sealed record SetUpInfo(string UserName, string Key, string Address, bool NeedsCode);

public sealed record SetUpRequest(string? Password, string? Code);

/// <param name="Name">The user name.</param>
/// <param name="ExpiresAt">When the person has to sign in again.</param>
/// <param name="IsSignInOn">False when the host was started without a sign-in, for one computer only.</param>
public sealed record SessionInfo(string Name, DateTimeOffset? ExpiresAt, bool IsSignInOn)
{
    /// <summary>Which of <see cref="Contracts.Permissions"/> the person has. The pages only hide with them, and the host checks each request.</summary>
    public required IReadOnlyList<string> Permissions { get; init; }
}

public sealed record AccountInfo
{
    public required Guid Id { get; init; }

    public required string UserName { get; init; }

    public required Role Role { get; init; }

    public required bool IsBlocked { get; init; }

    /// <summary>False until the person used the personal link.</summary>
    public required bool IsSetUp { get; init; }

    public required DateTimeOffset? LastSignIn { get; init; }

    public required IReadOnlyList<string> Providers { get; init; }
}

public sealed record AccountRequest(string? UserName, Role Role);

/// <summary>Null means that it stays as it is.</summary>
public sealed record AccountChange(Role? Role, bool? IsBlocked);

/// <param name="Address">Below the address of these pages. It is shown once.</param>
/// <param name="ExpiresAt">After that it does not work any more.</param>
public sealed record PersonalLinkInfo(string Address, DateTimeOffset ExpiresAt);

public sealed record KeyInfo
{
    public required Guid Id { get; init; }

    public required string Name { get; init; }

    public required KeyPurpose Purpose { get; init; }

    public required DateTimeOffset ExpiresAt { get; init; }

    public required DateTimeOffset? RevokedAt { get; init; }

    public required DateTimeOffset? LastUsedAt { get; init; }
}

public sealed record KeyRequest(string? Name, KeyPurpose Purpose, DateOnly ExpiresOn);

/// <param name="Key">It is shown once, and cannot be read again.</param>
/// <param name="Info">What it is for.</param>
public sealed record KeyCreated(string Key, KeyInfo Info);

public sealed record AuditLine
{
    public required long Id { get; init; }

    public required DateTimeOffset Time { get; init; }

    public required string Actor { get; init; }

    public required string Action { get; init; }

    public required string? Subject { get; init; }

    /// <summary>The whole rule before a change. Null when there was none.</summary>
    public string? Before { get; init; }

    /// <summary>The same after it.</summary>
    public string? After { get; init; }

    public required string? Provider { get; init; }

    /// <summary>Only for a refused sign-in.</summary>
    public required string? Address { get; init; }
}

/// <param name="Lines">The newest first.</param>
/// <param name="KeptDays">Older ones are deleted.</param>
/// <param name="HasMore">Ask again with the last id for the ones before.</param>
public sealed record AuditPage(IReadOnlyList<AuditLine> Lines, int KeptDays, bool HasMore);
