using System.Text;
using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Collector.Connection;

/// <summary>What "vardhall link" and "vardhall unlink" send to the hub.</summary>
internal sealed record LinkRequest
{
    /// <summary>With "env:" before it, it is a tag in Dependency-Track, and that takes 255.</summary>
    public const int MaximumPlaceName = 251;

    /// <summary>The path of the environment, cluster or VM.</summary>
    public required string Place { get; init; }

    /// <summary>The paths of what runs there, or does not any more. Empty with a file.</summary>
    public IReadOnlyList<string> Paths { get; init; } = [];

    /// <summary>A list of all the containers there. Only to link.</summary>
    public EnvironmentSbom? File { get; init; }

    /// <summary>For how long it counts, from now. Null for the time that the instance has chosen. Only to link.</summary>
    public int? Days { get; init; }

    /// <summary>Only says what would change.</summary>
    public bool IsDryRun { get; init; }

    /// <summary>Checks everything that can be checked without the hub. The command and the hub both do it.</summary>
    /// <exception cref="CollectionException">Something is wrong, so nothing of it may be used.</exception>
    public (ItemPath Place, IReadOnlyList<ItemPath> Targets) Read()
    {
        var place = ItemPath.Parse(Place);
        if ((place.Kind is not (ItemKind.Environment or ItemKind.Cluster or ItemKind.Vm)) || place.IsFolder)
        {
            throw new CollectionException($"{place} is not one environment or cluster, and not one VM. Correct ones are environments/contoso/test, clusters/cluster-1 and vms/web-01.");
        }

        if (place.Name.Trim().Length is 0 or > MaximumPlaceName)
        {
            throw new CollectionException($"The name of an environment, a cluster or a VM needs 1 to {MaximumPlaceName} characters.");
        }

        CheckText(place.Name);
        RenewRequest.CheckDays(Days);
        // JSON can leave a list out, or say null
        var paths = Paths ?? [];
        if ((File == null) == (paths.Count == 0))
        {
            throw new CollectionException(File == null ? "Nothing says what runs there. Name it, such as bundles/contoso-suite/7.1." : "Either a file or paths can say what runs there, and not both.");
        }

        // The rules for null do not reach into a list
        var targets = paths.Select(x => ItemPath.Parse(x ?? "")).ToList();
        foreach (var target in targets)
        {
            CheckTarget(place, target);
        }

        if (File != null)
        {
            Check(place, File);
        }

        return (place, targets);
    }

    private static void CheckTarget(ItemPath place, ItemPath target)
    {
        CheckText(target.Name);
        CheckText(target.Version ?? "");
        if (target.IsFolder)
        {
            throw new CollectionException($"{target} is a folder. Name one item with its version, such as bundles/contoso-suite/7.1.");
        }

        if (target.Kind == ItemKind.Environment)
        {
            throw new CollectionException($"{target} is an environment, and nothing can run an environment.");
        }

        if ((target.Kind == ItemKind.Vm) && (place.Kind == ItemKind.Vm))
        {
            throw new CollectionException($"{target} is a VM, and only an environment or a cluster can have VMs.");
        }

        if ((target.Kind == ItemKind.Cluster) && (place.Kind != ItemKind.Environment))
        {
            throw new CollectionException($"{target} is a cluster, and only an environment can be on a cluster.");
        }
    }

    private static void Check(ItemPath place, EnvironmentSbom file)
    {
        var kind = file.IsCluster ? ItemKind.Cluster : file.IsVm ? ItemKind.Vm : ItemKind.Environment;
        if ((kind != place.Kind) || !file.Name.Trim().Equals(place.Name.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new CollectionException($"The file is for {ItemPath.Create(kind, file.Name.Trim())}, and not for {place}.");
        }

        if (!string.IsNullOrWhiteSpace(file.Cluster))
        {
            CheckTarget(place, ItemPath.Create(ItemKind.Cluster, file.Cluster.Trim()));
        }

        // The rules for null do not reach into a list
        if (file.Containers.Any(x => string.IsNullOrWhiteSpace(x?.Name) || string.IsNullOrWhiteSpace(x.Version)))
        {
            throw new CollectionException("A container has no name or no version.");
        }

        foreach (var text in file.Containers.SelectMany(x => new[] { x.Name, x.Version }))
        {
            CheckText(text);
        }
    }

    // Such a name would never match, and the database does not take all of them
    private static void CheckText(string text)
    {
        if (text.Any(char.IsControl) || text.EnumerateRunes().Any(x => x == Rune.ReplacementChar) || (text.Length > ItemPath.MaximumLength))
        {
            throw new CollectionException($"A name or a version has more than {ItemPath.MaximumLength} characters, or some that no name can have.");
        }
    }
}
