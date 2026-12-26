using System.Text.RegularExpressions;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Vulnerabilities;
using Yextly.Vardhall.Web.Client.Contracts;
using Yextly.Vardhall.Web.Reading;

namespace Yextly.Vardhall.Web.Views;

internal static partial class SearchView
{
    public const int MinimumLength = 3;

    /// <summary>More than this is a word that is in half of all the names, and no person reads the result.</summary>
    public const int MaximumComponents = 5000;

    public static async Task<SearchResult> CreateAsync(HubReader reader, Snapshot snapshot, string query, CancellationToken cancellationToken)
    {
        if (VulnerabilityNumber().IsMatch(query))
        {
            var search = new VulnerabilitySearch(reader.Client, new SnapshotHub(snapshot));
            var affected = await search.FindAsync(query, cancellationToken).ConfigureAwait(false);

            return new SearchResult { Query = query, Vulnerability = CreateHit(snapshot, affected), Components = [], Builds = [] };
        }

        var (components, tooMany) = await FindComponentsAsync(reader.Client, snapshot, query, cancellationToken).ConfigureAwait(false);

        return new SearchResult
        {
            Query = query,
            Components = components,
            TooMany = tooMany,
            Builds = [.. snapshot.Projects
                .Where(x => x.IsActive && x.ToString().Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(x => x.LastImport)
                .Select(x => new BuildHit { Build = Snapshot.HasSbom(x) || x.IsBundle ? snapshot.CreateLink(x) : snapshot.CreateLink(x) with { Id = null }, Environments = snapshot.GetEnvironments(x) })],
        };
    }

    private static VulnerabilityHit CreateHit(Snapshot snapshot, AffectedBuilds affected) => new()
    {
        IsKnown = affected.Names.Count > 0,
        Names = affected.Names,
        Usage = FindingViews.GetUsage(snapshot, affected.Builds),
        Unused = snapshot.CreateLinks(affected.Builds.Where(x => !snapshot.IsInUse(x))),
        ObsoleteBuilds = affected.InactiveBuilds.Count,
    };

    private static async Task<(IReadOnlyList<ComponentHit> Components, int? TooMany)> FindComponentsAsync(DependencyTrackClient client, Snapshot snapshot, string query, CancellationToken cancellationToken)
    {
        // The name of an npm package can have a scope, which the hub stores apart
        var parts = query.StartsWith('@') ? query.Split('/', 2) : [query];
        var filter = query.StartsWith("pkg:", StringComparison.OrdinalIgnoreCase) ? $"purl={Uri.EscapeDataString(query)}"
            : parts.Length == 2 ? $"group={Uri.EscapeDataString(parts[0])}&name={Uri.EscapeDataString(parts[1])}"
            : $"name={Uri.EscapeDataString(query)}";
        var path = $"/v1/component/identity?excludeInactiveProjects=true&{filter}";

        var (_, total) = await client.SendAsync(HttpMethod.Get, $"{path}&pageNumber=1&pageSize=1", null, cancellationToken).ConfigureAwait(false);
        if (total > MaximumComponents)
        {
            return ([], total);
        }

        var items = await PagedList.ReadAsync(
            client,
            path,
            x => DependencyTrackClient.GetText(x, "uuid"),
            x => (Component: ComponentName.Parse(x), Project: Guid.TryParse(DependencyTrackClient.GetText(x["project"], "uuid"), out var id) ? id : throw new HubException("A component has no build. Is this Dependency-Track 5?")),
            cancellationToken).ConfigureAwait(false);

        // What a bundle lists is a build, and those are found by their own name
        var found = items
            .Select(x => (x.Component, Project: snapshot.Find(x.Project)))
            .Where(x => x.Project is { IsBundle: false })
            .Select(x => (x.Component, Project: x.Project!));

        return ([.. found
            .GroupBy(x => (x.Component.Type, x.Component.Name))
            .OrderByDescending(x => x.Key.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
            .ThenBy(x => x.Key.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => new ComponentHit
            {
                Name = x.Key.Name,
                Type = x.Key.Type,
                Versions = [.. x
                    .GroupBy(v => v.Component.Version, v => v)
                    .Select(v => CreateVersion(snapshot, v.Key, [.. v]))
                    .OrderByDescending(v => v.Usage.Count)
                    .ThenBy(v => v.Version, StringComparer.Ordinal)],
            })], null);
    }

    private static ComponentVersion CreateVersion(Snapshot snapshot, string version, IReadOnlyList<(ComponentName Component, HubProject Project)> places)
    {
        List<HubProject> projects = [.. places.Select(x => x.Project).DistinctBy(x => x.Uuid)];
        var keys = places.Select(x => x.Component.Key).ToHashSet(StringComparer.Ordinal);
        var known = projects.Select(snapshot.GetFindings).ToList();
        var findings = known.OfType<IReadOnlyList<Finding>>().SelectMany(x => x).Where(x => keys.Contains(x.Component.Key)).ToList();

        return new ComponentVersion
        {
            Version = version,
            Rating = findings.Select(x => x.Vulnerability.GetRating()).MaxBy(x => (x.Severity, x.Score ?? 0)),
            Vulnerabilities = known.Contains(null) ? null : [.. findings.Select(x => x.Vulnerability.Id).Distinct().Order(StringComparer.Ordinal)],
            Usage = FindingViews.GetUsage(snapshot, projects),
            Unused = snapshot.CreateLinks(projects.Where(x => !snapshot.IsInUse(x))),
        };
    }

    // The sources of Dependency-Track have other forms too. A number that is not recognized is searched as a name, and the page says so
    [GeneratedRegex("^(CVE|GHSA|OSV|JVNDB|SNYK|SONATYPE|MAL|PYSEC|RUSTSEC|GO|DSA|DLA|USN|VULNDB)-[A-Za-z0-9:.-]*[0-9a-z]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VulnerabilityNumber();
}
