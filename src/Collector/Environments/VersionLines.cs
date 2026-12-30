using System.Text.RegularExpressions;
using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Environments;

/// <summary>Finds the newest build of each version line, such as 1.4. It stays checked even when nobody uses it yet, until somebody retires it.</summary>
internal static partial class VersionLines
{
    public const string TagPrefix = "line:";

    /// <summary>The tag of a retired build. Earlier versions of Vardhall read it, and people added it by hand. Now it is only written.</summary>
    public const string PruneTag = "prune";

    public static bool IsMarkedForPruning(HubProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return project.Tags.Any(IsPruneTag);
    }

    public static bool IsPruneTag(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        return tag.Trim().Equals(PruneTag, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The names of its lines, such as 1.4.</summary>
    public static IReadOnlySet<string> GetLines(HubProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return project.Tags.Select(x => x.Trim()).Where(IsLineTag).Select(x => x[TagPrefix.Length..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The newest builds, without the retired ones. The build before a retired one does not take its place.</summary>
    /// <remarks>A version may be no number, and an old build can be uploaded again. So the highest version and the last upload both count.</remarks>
    public static IReadOnlySet<Guid> FindNewest(IReadOnlyList<HubProject> containers, Func<HubProject, bool> isRetired)
    {
        ArgumentNullException.ThrowIfNull(containers);
        ArgumentNullException.ThrowIfNull(isRetired);

        var lines = containers
            .SelectMany(x => x.Tags.Select(t => t.Trim()).Where(IsLineTag).Select(t => (Key: (x.Name.ToUpperInvariant(), t.ToUpperInvariant()), Project: x)))
            .GroupBy(x => x.Key, x => x.Project);

        return lines
            .SelectMany(x => new[] { x.MaxBy(p => p.Version ?? "", _byVersion), x.Where(p => p.LastImport != null).MaxBy(p => p.LastImport) })
            .OfType<HubProject>()
            .Where(x => !isRetired(x))
            .Select(x => x.Uuid)
            .ToHashSet();
    }

    private static readonly Comparer<string> _byVersion = Comparer<string>.Create(Compare);

    private static bool IsLineTag(string tag) => tag.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase);

    // 1.10 is newer than 1.9, and 1.4.0 is newer than 1.4.0-rc.1
    private static int Compare(string left, string right)
    {
        var (first, second) = (left.Split('-', 2), right.Split('-', 2));
        var result = CompareParts(first[0], second[0]);

        return result != 0 ? result
            : (first.Length == 2) && (second.Length == 2) ? CompareParts(first[1], second[1])
            : second.Length.CompareTo(first.Length);
    }

    private static int CompareParts(string left, string right)
    {
        foreach (var (first, second) in Parts().Matches(left).Zip(Parts().Matches(right), (x, y) => (x.Value, y.Value)))
        {
            var result = char.IsAsciiDigit(first[0]) && char.IsAsciiDigit(second[0])
                ? CompareNumbers(first.TrimStart('0'), second.TrimStart('0'))
                : string.CompareOrdinal(first, second);
            if (result != 0)
            {
                return result;
            }
        }

        return left.Length.CompareTo(right.Length);
    }

    // As text, because a number such as a date with the time can be too long for a type
    private static int CompareNumbers(string left, string right) =>
        left.Length != right.Length ? left.Length.CompareTo(right.Length) : string.CompareOrdinal(left, right);

    [GeneratedRegex("[0-9]+|[^0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex Parts();
}
