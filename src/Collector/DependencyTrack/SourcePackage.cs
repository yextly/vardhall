using Yextly.Vardhall.Collector.Images;

namespace Yextly.Vardhall.Collector.DependencyTrack;

/// <summary>What the package of a Linux distribution was built from. The distribution publishes its fixes for this one.</summary>
/// <param name="Release">The distribution with its release, such as ubuntu-24.04.</param>
/// <param name="Name">Such as openssl.</param>
/// <param name="Version">Its own version, which can be another one than that of the installed package.</param>
internal sealed record SourcePackage(string Release, string Name, string Version)
{
    /// <returns>Null when one of the three is not known for sure.</returns>
    public static SourcePackage? Find(string? purl) =>
        (purl != null) && (SourcePackageName.FindOrigin(purl) is { Release: { } release } origin) && release.StartsWith($"{origin.Distribution}-", StringComparison.Ordinal)
            ? new SourcePackage(release, origin.Name, origin.Version)
            : null;
}
