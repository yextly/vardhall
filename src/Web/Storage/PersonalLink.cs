namespace Yextly.Vardhall.Web.Storage;

internal sealed class PersonalLink
{
    public required Guid Id { get; init; }

    public required byte[] TokenHash { get; init; }

    public required Guid AccountId { get; init; }

    public Account Account { get; init; } = null!;

    public required DateTimeOffset ExpiresAt { get; init; }
}
