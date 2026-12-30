namespace Yextly.Vardhall.Collector.Environments;

/// <summary>The tags that say in Dependency-Track where a build is in use. Vardhall writes them, and reads them only once, to take over what an earlier version wrote.</summary>
internal static class EnvironmentTags
{
    public const string Prefix = "env:";

    public static bool IsTag(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        return tag.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The environments that the tags of a build name, in small letters.</summary>
    public static IReadOnlySet<string> GetNames(IEnumerable<string> tags) =>
        tags.Select(x => x.Trim()).Where(IsTag).Select(x => Normalize(x[Prefix.Length..])).ToHashSet(StringComparer.Ordinal);

    // Dependency-Track can change the case of a tag
#pragma warning disable CA1308
    public static string Normalize(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Trim().ToLowerInvariant();
    }
#pragma warning restore CA1308
}
