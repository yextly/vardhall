using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Collector.Connection;

/// <summary>What "vardhall retire" sends to the hub.</summary>
internal sealed record RetireRequest
{
    /// <summary>The paths of items or folders.</summary>
    public required IReadOnlyList<string> Paths { get; init; }

    /// <summary>Only the builds of this version line. Null for all.</summary>
    public string? Line { get; init; }

    /// <summary>Whether everything in a folder can go. Without it, the answer only says what is in there.</summary>
    public bool IsRecursive { get; init; }

    /// <summary>Takes a retirement back.</summary>
    public bool IsUndo { get; init; }

    /// <summary>Only says what would change.</summary>
    public bool IsDryRun { get; init; }

    /// <summary>Checks everything that can be checked without the hub. The command and the hub both do it.</summary>
    /// <exception cref="CollectionException">Something is wrong, so nothing of it may be used.</exception>
    public IReadOnlyList<ItemPath> Read()
    {
        // JSON can say null
        if (Paths is not { Count: > 0 } texts)
        {
            throw new CollectionException("Nothing says what to retire. Name it, such as bundles/contoso-suite/7.1 or environments/contoso/test.");
        }

        List<ItemPath> paths = [.. texts.Select(x => ItemPath.Parse(x ?? ""))];
        if ((Line != null) && string.IsNullOrWhiteSpace(Line))
        {
            throw new CollectionException("The version line is empty. Write it such as 26.2.");
        }

        if ((Line != null) && (paths.Find(x => !x.IsFolder || !ItemPath.HasVersions(x.Kind)) is { } path))
        {
            throw new CollectionException($"{path} has no version lines. Name all versions of something with a / at the end, such as bundles/contoso-suite/.");
        }

        if (paths.Find(x => x.Kind == ItemKind.Vm) is { } vm)
        {
            throw new CollectionException($"{vm} is a VM, and VMs cannot be retired yet.");
        }

        if (IsUndo && (paths.Find(x => x.Kind == ItemKind.Environment) is { } environment))
        {
            throw new CollectionException($"{environment} cannot come back, because nobody knows what runs there. Use \"vardhall link\".");
        }

        return paths;
    }
}
