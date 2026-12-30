using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Collector.Connection;

/// <summary>What "vardhall renew" sends to the hub.</summary>
internal sealed record RenewRequest
{
    /// <summary>The longest time that somebody can ask for.</summary>
    public const int MaximumDays = 365;

    /// <summary>The paths of items or folders.</summary>
    public required IReadOnlyList<string> Paths { get; init; }

    /// <summary>For how long, from now. Null for the time that the instance has chosen.</summary>
    public int? Days { get; init; }

    /// <summary>Only says what would change.</summary>
    public bool IsDryRun { get; init; }

    /// <summary>Checks everything that can be checked without the hub. The command and the hub both do it.</summary>
    /// <exception cref="CollectionException">Something is wrong, so nothing of it may be used.</exception>
    public IReadOnlyList<ItemPath> Read()
    {
        CheckDays(Days);
        // JSON can say null
        if (Paths is not { Count: > 0 } texts)
        {
            throw new CollectionException("Nothing says what to renew. Name it, such as bundles/contoso-suite/7.1 or environments/contoso/test.");
        }

        List<ItemPath> paths = [.. texts.Select(x => ItemPath.Parse(x ?? ""))];
        return paths.Find(x => x.Kind == ItemKind.Vm) is { } vm ? throw new CollectionException($"{vm} has no time, so there is nothing to renew.") : paths;
    }

    /// <exception cref="CollectionException">It is too short or too long.</exception>
    public static void CheckDays(int? days)
    {
        if (days is < 1 or > MaximumDays)
        {
            throw new CollectionException($"The time has to be 1 to {MaximumDays} days.");
        }
    }
}
