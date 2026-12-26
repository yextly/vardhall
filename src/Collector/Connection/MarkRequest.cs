using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Collector.Connection;

/// <summary>What "vardhall mark" sends to the hub.</summary>
internal sealed record MarkRequest
{
    public const int MaximumDays = 365;

    public required IReadOnlyList<EnvironmentSbom> Environments { get; init; }

    /// <summary>Environments that a person confirmed as gone.</summary>
    public required IReadOnlyList<string> Removed { get; init; }

    /// <summary>How old a file may be before it is not trusted.</summary>
    public required int MaximumAgeDays { get; init; }

    public required bool DeactivateApplications { get; init; }

    /// <summary>Only says what would change.</summary>
    public required bool IsDryRun { get; init; }

    /// <summary>Refuses what the command would not have sent.</summary>
    public void Check()
    {
        if (MaximumAgeDays is < 1 or > MaximumDays)
        {
            throw new CollectionException($"The age has to be from 1 to {MaximumDays} days.");
        }

        if (Environments.Count == 0)
        {
            throw new CollectionException("There is no environment.");
        }

        // The rules for null do not reach into a list
        if (Environments.Any(x => string.IsNullOrWhiteSpace(x?.Name) || x.Containers.Any(c => string.IsNullOrWhiteSpace(c?.Name) || string.IsNullOrWhiteSpace(c.Version))) || Removed.Any(string.IsNullOrWhiteSpace))
        {
            throw new CollectionException("An environment or a container has no name or no version.");
        }

        if (Environments.GroupBy(x => x.Name.Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(x => x.Count() > 1) is { } twice)
        {
            throw new CollectionException($"The environment {twice.Key} is there twice.");
        }
    }
}
