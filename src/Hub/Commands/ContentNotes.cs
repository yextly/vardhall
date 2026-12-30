using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Uploads;

namespace Yextly.Vardhall.Hub.Commands;

/// <summary>Names where a container and a bundle say something different about the applications inside. The container counts.</summary>
internal static class ContentNotes
{
    private const int MaximumNotes = 20;

    /// <param name="content">What the upload of the container said.</param>
    /// <param name="bundles">What the bundles themselves say.</param>
    public static IReadOnlyList<string> CreateForContainer(ContainerContent content, IReadOnlyList<Bundle> bundles)
    {
        var key = GetKey(content.Container);
        return Shorten([.. bundles
            .Where(x => x.Project.IsActive)
            .SelectMany(x => x.Containers.Where(c => GetKey(c.Key) == key).Select(c => Compare(content, ItemPath.Create(ItemKind.Bundle, x.Project.Name, x.Project.Version), c.Value)))
            .OfType<string>()
            .Order(StringComparer.Ordinal)]);
    }

    /// <param name="bundle">The upload.</param>
    /// <param name="contents">What the containers say about themselves.</param>
    public static IReadOnlyList<string> CreateForBundle(SbomUpload bundle, IReadOnlyList<ContainerContent> contents)
    {
        var own = contents.ToLookup(x => GetKey(x.Container));
        return Shorten([.. bundle.Contents
            .SelectMany(x => own[GetKey(x.Container)].Select(c => Compare(c, ItemPath.Create(ItemKind.Bundle, bundle.Name, bundle.Version), x.Applications)))
            .OfType<string>()
            .Order(StringComparer.Ordinal)]);
    }

    /// <returns>Null when both say the same, or the bundle says nothing.</returns>
    private static string? Compare(ContainerContent own, ItemPath bundle, IReadOnlySet<ApplicationReference> listed)
    {
        var onlyOwn = Find(own.Applications, listed);
        var onlyListed = Find(listed, own.Applications);
        return (listed.Count == 0) || (onlyOwn.Count + onlyListed.Count == 0) ? null
            : $"{ItemPath.Create(ItemKind.Container, own.Container.Name, own.Container.Version)} and {bundle} name different applications, and the container counts.{Describe("container", onlyOwn)}{Describe("bundle", onlyListed)}";
    }

    private static List<string> Find(IReadOnlySet<ApplicationReference> applications, IReadOnlySet<ApplicationReference> others)
    {
        var known = others.Select(x => BundleLinks.GetKey(x.Name, x.Version)).ToHashSet();
        return [.. applications.Where(x => !known.Contains(BundleLinks.GetKey(x.Name, x.Version))).Select(x => ItemPath.Create(ItemKind.Application, x.Name, x.Version).ToString()).Order(StringComparer.Ordinal)];
    }

    private static string Describe(string source, List<string> applications) => applications.Count == 0 ? "" : $" Only the {source} has {string.Join(", ", applications)}.";

    private static List<string> Shorten(List<string> notes) =>
        notes.Count <= MaximumNotes ? notes : [.. notes.Take(MaximumNotes), $"{notes.Count - MaximumNotes} more like these are not shown."];

    private static (string Name, string? Version) GetKey(ContainerReference container) => BundleLinks.GetKey(container.Name, container.Version);
}
