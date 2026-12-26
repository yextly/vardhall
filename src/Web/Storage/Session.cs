namespace Yextly.Vardhall.Web.Storage;

/// <summary>Kept here and not in the cookie, so blocking an account works at the next request.</summary>
internal sealed class Session
{
    public required byte[] TokenHash { get; init; }

    public required Guid AccountId { get; init; }

    public Account Account { get; init; } = null!;

    public required string Provider { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset ExpiresAt { get; init; }

    /// <summary>Set when the session opens only the page that sets up the account. The key goes to the account when the person proved to have it.</summary>
    public string? NewAuthenticatorKey { get; init; }

    /// <summary>The personal link that opened the set-up.</summary>
    public Guid? LinkId { get; init; }
}
