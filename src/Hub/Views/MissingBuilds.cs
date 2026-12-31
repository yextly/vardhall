using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

/// <summary>Finds what the active bundles list, the active containers have inside or the environments run, and the hub has no SBOM for. Nothing about it was checked.</summary>
internal static class MissingBuilds
{
    public static IReadOnlyList<MissingBuild> Find(Snapshot snapshot)
    {
        var missing = snapshot.UncheckedItems
            .Select(x => (Build: snapshot.CreateLink(x.Target), Bundle: (HubProject?)null, Container: (BuildLink?)null, Environments: (IReadOnlyList<string>)[x.Environment]))
            .ToList();

        foreach (var bundle in snapshot.Bundles.Where(x => x.Project.IsActive))
        {
            foreach (var (container, applications) in bundle.Containers)
            {
                var link = snapshot.CreateLink(container);
                if (link.Id == null)
                {
                    missing.Add((link, bundle.Project, null, []));
                }

                var environments = snapshot.Usage.GetPlaces(container).ToList();
                missing.AddRange(applications.Select(snapshot.CreateLink).Where(x => x.Id == null).Select(x => (x, (HubProject?)bundle.Project, (BuildLink?)null, (IReadOnlyList<string>)environments)));
            }
        }

        var active = snapshot.Projects.Where(x => x.IsActive && x.IsContainer).Select(x => BundleLinks.GetKey(x.Name, x.Version)).ToHashSet();
        foreach (var (container, applications) in snapshot.Contents)
        {
            var environments = snapshot.Usage.GetPlaces(container).ToList();
            if (active.Contains(BundleLinks.GetKey(container.Name, container.Version)) || (environments.Count > 0))
            {
                missing.AddRange(applications.Select(snapshot.CreateLink).Where(x => x.Id == null).Select(x => (x, (HubProject?)null, (BuildLink?)snapshot.CreateLink(container), (IReadOnlyList<string>)environments)));
            }
        }

        return [.. missing
            .GroupBy(x => (x.Build.Kind, Key: BundleLinks.GetKey(x.Build.Name, x.Build.Version)))
            .Select(x => new MissingBuild
            {
                Build = x.First().Build,
                Bundles = snapshot.CreateLinks(x.Select(b => b.Bundle).OfType<HubProject>()),
                Containers = Snapshot.Sort(x.Select(b => b.Container).OfType<BuildLink>().Distinct()),
                Environments = [.. x.SelectMany(b => b.Environments).Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase)],
            })
            .OrderByDescending(x => x.Environments.Count)
            .ThenBy(x => x.Build.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Build.Version, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>For a page, where a VM in an environment is no other environment, and is not in itself.</summary>
    public static MissingBuild Show(Snapshot snapshot, MissingBuild build)
    {
        ArgumentNullException.ThrowIfNull(build);
        return build with { Environments = [.. snapshot.LeaveOutVms(build.Environments).Where(x => (build.Build.Kind != BuildKind.Vm) || (x != EnvironmentTags.Normalize(build.Build.Name)) || !snapshot.Usage.IsVm(x))] };
    }
}
