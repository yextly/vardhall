using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

/// <summary>Finds what the active bundles list or the environments run, and the hub has no SBOM for. Nothing about it was checked.</summary>
internal static class MissingBuilds
{
    public static IReadOnlyList<MissingBuild> Find(Snapshot snapshot)
    {
        var missing = snapshot.UncheckedContainers
            .Select(x => (Build: snapshot.CreateLink(x.Container), Bundle: (HubProject?)null, Environments: (IReadOnlyList<string>)[x.Environment]))
            .ToList();

        foreach (var bundle in snapshot.Bundles.Where(x => x.Project.IsActive))
        {
            foreach (var (container, applications) in bundle.Containers)
            {
                var link = snapshot.CreateLink(container);
                if (link.Id == null)
                {
                    missing.Add((link, bundle.Project, []));
                }

                var environments = snapshot.GetContainers(container).SelectMany(snapshot.GetEnvironments).ToList();
                missing.AddRange(applications.Select(snapshot.CreateLink).Where(x => x.Id == null).Select(x => (x, (HubProject?)bundle.Project, (IReadOnlyList<string>)environments)));
            }
        }

        return [.. missing
            .GroupBy(x => (x.Build.Kind, Key: BundleLinks.GetKey(x.Build.Name, x.Build.Version)))
            .Select(x => new MissingBuild
            {
                Build = x.First().Build,
                Bundles = snapshot.CreateLinks(x.Select(b => b.Bundle).OfType<HubProject>()),
                Environments = [.. x.SelectMany(b => b.Environments).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)],
            })
            .OrderByDescending(x => x.Environments.Count)
            .ThenBy(x => x.Build.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Build.Version, StringComparer.OrdinalIgnoreCase)];
    }
}
