using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Hub.Links;

/// <summary>What an environment or a cluster runs. It has no id of Dependency-Track, because its SBOM can come later, or be deleted and uploaded again.</summary>
/// <param name="Kind">A cluster, bundle, container or application.</param>
/// <param name="Name">As it was given.</param>
/// <param name="Version">Null for a cluster.</param>
internal sealed record LinkTarget(ItemKind Kind, string Name, string? Version)
{
    public (ItemKind Kind, (string Name, string? Version) Key) Key => (Kind, BundleLinks.GetKey(Name, Version));

    public string Path => ItemPath.Create(Kind, Name, Version).ToString();

    public ContainerReference Container => new() { Name = Name, Version = Version ?? "" };

    /// <summary>Whether this names the build. A cluster without a version names all of its SBOMs.</summary>
    public bool IsFor(LinkTarget build)
    {
        ArgumentNullException.ThrowIfNull(build);
        return Kind == ItemKind.Cluster ? (build.Kind == Kind) && (EnvironmentTags.Normalize(build.Name) == EnvironmentTags.Normalize(Name)) : Key == build.Key;
    }

    public static LinkTarget Create(ContainerReference container)
    {
        ArgumentNullException.ThrowIfNull(container);
        return new LinkTarget(ItemKind.Container, container.Name, container.Version);
    }
}
