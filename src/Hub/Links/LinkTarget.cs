using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Hub.Links;

/// <summary>What an environment, a cluster or a VM runs. It has no id of Dependency-Track, because its SBOM can come later, or be deleted and uploaded again.</summary>
/// <param name="Kind">A cluster, VM, bundle, container or application.</param>
/// <param name="Name">As it was given.</param>
/// <param name="Version">Null for a cluster and a VM. A device from before Vardhall knew VMs has one, also in the links to it.</param>
internal sealed record LinkTarget(ItemKind Kind, string Name, string? Version)
{
    public (ItemKind Kind, (string Name, string? Version) Key) Key => (Kind, BundleLinks.GetKey(Name, Kind == ItemKind.Vm ? Version ?? "" : Version));

    public string Path => ItemPath.Create(Kind, Name, Version).ToString();

    public ContainerReference Container => new() { Name = Name, Version = Version ?? "" };

    /// <summary>Whether this names the build. A cluster or a VM without a version names all of its SBOMs, and the VM itself has the name of its old device.</summary>
    public bool IsFor(LinkTarget build)
    {
        ArgumentNullException.ThrowIfNull(build);
        return (Kind == ItemKind.Cluster) || ((Kind == ItemKind.Vm) && (string.IsNullOrEmpty(Version) || string.IsNullOrEmpty(build.Version))) ? (build.Kind == Kind) && (EnvironmentTags.Normalize(build.Name) == EnvironmentTags.Normalize(Name)) : Key == build.Key;
    }

    /// <summary>What an application is called that was a device all the time.</summary>
    public static LinkTarget CreateDevice(LinkTarget application)
    {
        ArgumentNullException.ThrowIfNull(application);
        return new LinkTarget(ItemKind.Vm, EnvironmentTags.Normalize(application.Name), application.Version);
    }

    public static LinkTarget Create(ContainerReference container)
    {
        ArgumentNullException.ThrowIfNull(container);
        return new LinkTarget(ItemKind.Container, container.Name, container.Version);
    }
}
