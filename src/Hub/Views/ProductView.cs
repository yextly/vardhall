using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

internal static class ProductView
{
    public static ProductList Create(Snapshot snapshot) => new()
    {
        Applications = CreateProducts(snapshot, snapshot.Projects.Where(x => x.IsApplication)),
        Containers = CreateProducts(snapshot, snapshot.Projects.Where(x => x.IsContainer)),
        Clusters = CreateProducts(snapshot, snapshot.Projects.Where(x => x.IsCluster)),
        Vms = CreateProducts(snapshot, snapshot.Projects.Where(x => x.IsVm)),
        Bundles = [.. snapshot.Bundles
            .OrderByDescending(x => x.Project.IsActive)
            .ThenBy(x => x.Project.Name, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(x => x.Project.LastImport)
            .Select(x => CreateBundle(snapshot, x))],
    };

    private static List<Product> CreateProducts(Snapshot snapshot, IEnumerable<HubProject> projects) =>
        [.. projects
            .Where(Snapshot.HasSbom)
            .GroupBy(x => x.ProductKey)
            .Select(x => CreateProduct(snapshot, x.First().Name, [.. x]))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)];

    private static Product CreateProduct(Snapshot snapshot, string name, IReadOnlyList<HubProject> versions)
    {
        var used = versions.Where(snapshot.IsInUse).ToList();
        var newest = snapshot.GetNewest(versions[0]);
        var findings = used.Select(snapshot.GetFindings).ToList();

        return new Product
        {
            Name = name,
            Newest = newest == null ? null : snapshot.CreateLink(newest),
            NewestImportedAt = newest?.LastImport,
            Environments = used.SelectMany(snapshot.GetEnvironments).Distinct(StringComparer.Ordinal).Count(),
            VersionsInUse = used.Count,
            MostUsed = used.MaxBy(x => snapshot.GetEnvironments(x).Count) is { } most ? snapshot.CreateLink(most) : null,
            // One build that is not known makes the whole number unknown
            FindingsInUse = findings.Contains(null) ? null : findings.SelectMany(x => x!).Where(x => snapshot.GetEnvironments(x, FindingGroup.Open).Any()).DistinctBy(FindingKey.Create).Count(),
            FindingsInNewest = newest == null ? null : snapshot.CountFindings(newest),
        };
    }

    private static BundleSummary CreateBundle(Snapshot snapshot, Bundle bundle)
    {
        // A bundle also runs where all its containers do, although nobody named it
        var places = bundle.Containers.Keys.Select(x => snapshot.Usage.GetPlaces(x)).ToList();
        var environments = snapshot.GetEnvironments(bundle.Project)
            .Concat(places.Count == 0 ? [] : places.Skip(1).Aggregate(places[0], (x, next) => x.Intersect(next, StringComparer.Ordinal)))
            .Distinct(StringComparer.Ordinal)
            .Count();

        return new BundleSummary
        {
            Build = snapshot.CreateLink(bundle.Project),
            IsLatest = bundle.Project.IsLatest,
            Applications = Snapshot.Sort(bundle.Containers.Values.SelectMany(x => x).Distinct().Select(snapshot.CreateLink)),
            Containers = places.Count,
            Environments = (places.Count == 0) && (environments == 0) ? null : environments,
        };
    }
}
