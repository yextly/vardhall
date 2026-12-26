using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Web.Storage;

/// <summary>Lets a pipeline or a collector in. It belongs to no person, so it keeps working when somebody leaves.</summary>
internal sealed class ApiKey
{
    public required Guid Id { get; init; }

    public required byte[] TokenHash { get; init; }

    public required string Name { get; init; }

    public required KeyPurpose Purpose { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset ExpiresAt { get; init; }

    public DateTimeOffset? RevokedAt { get; set; }

    public DateTimeOffset? LastUsedAt { get; set; }
}
