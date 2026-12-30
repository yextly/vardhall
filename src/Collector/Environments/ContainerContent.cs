using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Environments;

/// <summary>Which applications are inside a container, as somebody said it.</summary>
internal sealed record ContainerContent(ContainerReference Container, IReadOnlySet<ApplicationReference> Applications)
{
    /// <summary>Those whose container is still somewhere. One that is in no list is gone, and what was inside of it says nothing any more.</summary>
    /// <param name="contents">What the containers say about themselves.</param>
    /// <param name="projects">Everything in the hub, inactive builds included.</param>
    /// <param name="bundles">All the bundles.</param>
    /// <param name="running">What runs somewhere, also without an SBOM.</param>
    public static IReadOnlyList<ContainerContent> FindCurrent(IReadOnlyList<ContainerContent> contents, IReadOnlyList<HubProject> projects, IReadOnlyList<Bundle> bundles, IEnumerable<ContainerReference> running)
    {
        ArgumentNullException.ThrowIfNull(contents);

        if (contents.Count == 0)
        {
            return contents;
        }

        // After a failed upload the hub does not know what an entry is
        var known = projects.Where(x => x.IsContainer || x.IsEmpty).Select(x => BundleLinks.GetKey(x.Name, x.Version))
            .Concat(bundles.SelectMany(x => x.Containers.Keys).Concat(running).Select(x => BundleLinks.GetKey(x.Name, x.Version)))
            .ToHashSet();
        return [.. contents.Where(x => known.Contains(BundleLinks.GetKey(x.Container.Name, x.Container.Version)))];
    }
}
