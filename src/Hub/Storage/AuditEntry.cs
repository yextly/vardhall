namespace Yextly.Vardhall.Hub.Storage;

internal sealed class AuditEntry
{
    public const int MaximumSubject = 300;

    public long Id { get; init; }

    public required DateTimeOffset Time { get; init; }

    public required string Actor { get; init; }

    public required string Action { get; init; }

    /// <summary>The account, key, build or environments that it was done to.</summary>
    public string? Subject { get; init; }

    public string? Provider { get; init; }

    /// <summary>Where a refused sign-in came from. It is about a person, so nothing else has it.</summary>
    public string? Address { get; init; }
}
