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
        var missing = snapshot.UncheckedContainers
            .Select(x => (Build: snapshot.CreateLink(x.Container), Bundle: (HubProject?)null, Container: (BuildLink?)null, Environments: (IReadOnlyList<string>)[x.Environment]))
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

                var environments = snapshot.GetContainers(container).SelectMany(snapshot.GetEnvironments).ToList();
                missing.AddRange(applications.Select(snapshot.CreateLink).Where(x => x.Id == null).Select(x => (x, (HubProject?)bundle.Project, (BuildLink?)null, (IReadOnlyList<string>)environments)));
            }
        }

        var active = snapshot.Projects.Where(x => x.IsActive && x.IsContainer).Select(x => BundleLinks.GetKey(x.Name, x.Version)).ToHashSet();
        foreach (var (container, applications) in snapshot.Contents)
        {
            var key = BundleLinks.GetKey(container.Name, container.Version);
            var environments = snapshot.GetContainers(container).SelectMany(snapshot.GetEnvironments)
                .Concat(snapshot.UncheckedContainers.Where(x => BundleLinks.GetKey(x.Container.Name, x.Container.Version) == key).Select(x => x.Environment))
                .ToList();
            if (active.Contains(key) || (environments.Count > 0))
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
                Environments = [.. x.SelectMany(b => b.Environments).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)],
            })
            .OrderByDescending(x => x.Environments.Count)
            .ThenBy(x => x.Build.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Build.Version, StringComparer.OrdinalIgnoreCase)];
    }
}
