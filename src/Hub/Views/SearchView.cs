using System.Text.RegularExpressions;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

internal static partial class SearchView
{
    public const int MinimumLength = 3;

    /// <summary>More than this is a word that is in half of all the names, and no person reads the result.</summary>
    public const int MaximumComponents = 5000;

    /// <returns>The result, and what is missing in it.</returns>
    public static async Task<(SearchResult Result, IReadOnlyList<Problem> Problems)> CreateAsync(HubReader reader, Snapshot snapshot, string query, CancellationToken cancellationToken)
    {
        if (VulnerabilityNumber().IsMatch(query))
        {
            var (names, ids, failures) = await reader.FindVulnerabilityAsync(query, cancellationToken).ConfigureAwait(false);
            return (new SearchResult { Query = query, Vulnerability = CreateHit(snapshot, names, ids), Components = [], Builds = [] }, [.. failures, .. FindUnknown(snapshot, ids)]);
        }

        var (items, total) = await reader.FindComponentsAsync(query, MaximumComponents, cancellationToken).ConfigureAwait(false);
        var isTooMany = total > MaximumComponents;

        return (new SearchResult
        {
            Query = query,
            Components = isTooMany ? [] : CreateHits(snapshot, query, items),
            TooMany = isTooMany ? total : null,
            Builds = [.. snapshot.Projects
                .Where(x => x.IsActive && x.ToString().Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(x => x.LastImport)
                .Select(x => new BuildHit { Build = Snapshot.HasSbom(x) || x.IsBundle ? snapshot.CreateLink(x) : snapshot.CreateLink(x) with { Id = null }, Environments = snapshot.GetEnvironments(x) })],
        }, FindUnknown(snapshot, items.Select(x => x.Build)));
    }

    // The search is newer than the list of builds
    private static IReadOnlyList<Problem> FindUnknown(Snapshot snapshot, IEnumerable<Guid> builds) =>
        builds.Where(x => snapshot.Find(x) == null).Distinct().Count() is var count and > 0
            ? [new($"{Text.Count(count, "build")} in this result {(count == 1 ? "is" : "are")} missing here until the next reading, because {(count == 1 ? "it is" : "they are")} newer than the list of builds.")]
            : [];

    private static VulnerabilityHit CreateHit(Snapshot snapshot, IReadOnlyList<string> names, IReadOnlyList<Guid> builds)
    {
        List<HubProject> projects = [.. builds.Select(snapshot.Find).OfType<HubProject>()];
        List<HubProject> active = [.. projects.Where(x => x.IsActive)];

        return new VulnerabilityHit
        {
            IsKnown = names.Count > 0,
            Names = names,
            Usage = FindingViews.GetUsage(snapshot, active),
            Unused = snapshot.CreateLinks(active.Where(x => !snapshot.IsInUse(x))),
            ObsoleteBuilds = projects.Count - active.Count,
        };
    }

    private static IReadOnlyList<ComponentHit> CreateHits(Snapshot snapshot, string query, IReadOnlyList<(ComponentName Component, Guid Build)> items)
    {
        // What a bundle lists is a build, and those are found by their own name
        var found = items
            .Select(x => (x.Component, Project: snapshot.Find(x.Build)))
            .Where(x => x.Project is { IsBundle: false })
            .Select(x => (x.Component, Project: x.Project!));

        return [.. found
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
            })];
    }

    private static ComponentVersion CreateVersion(Snapshot snapshot, string version, IReadOnlyList<(ComponentName Component, HubProject Project)> places)
    {
        List<HubProject> projects = [.. places.Select(x => x.Project).DistinctBy(x => x.Uuid)];
        var keys = places.Select(x => x.Component.Key).ToHashSet(StringComparer.Ordinal);
        // Also what somebody decided about, because the question is where something is
        var known = projects.Select(snapshot.GetAllFindings).ToList();
        var findings = known.OfType<IReadOnlyList<Finding>>().SelectMany(x => x).Where(x => keys.Contains(x.Component.Key)).ToList();

        return new ComponentVersion
        {
            Version = version,
            Rating = findings.Select(x => x.Vulnerability.GetRating()).MaxBy(x => (x.Severity, x.Score ?? 0)),
            Vulnerabilities = known.Contains(null) || ((findings.Count == 0) && !projects.TrueForAll(snapshot.KnowsFindings)) ? null : [.. findings.Select(x => x.Vulnerability.Id).Distinct().Order(StringComparer.Ordinal)],
            Usage = FindingViews.GetUsage(snapshot, projects),
            Unused = snapshot.CreateLinks(projects.Where(x => !snapshot.IsInUse(x))),
        };
    }

    // The sources of Dependency-Track have other forms too. A number that is not recognized is searched as a name, and the page says so
    [GeneratedRegex("^(CVE|GHSA|OSV|JVNDB|SNYK|SONATYPE|MAL|PYSEC|RUSTSEC|GO|DSA|DLA|USN|VULNDB)-[A-Za-z0-9:.-]*[0-9a-z]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VulnerabilityNumber();
}
