using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

internal static class FindingViews
{
    /// <param name="snapshot">The reading.</param>
    /// <param name="use">Which builds. Null for all.</param>
    /// <param name="isSevere">Only high and critical ones.</param>
    /// <param name="environment">Only what this environment uses. Null for all.</param>
    /// <param name="take">The longest list to return.</param>
    public static FindingList GetList(Snapshot snapshot, FindingUse? use, bool isSevere, string? environment, int take)
    {
        var all = Summarize(snapshot, environment).ToList();
        if ((snapshot.Findings == null) || ((all.Count == 0) && !snapshot.IsComplete))
        {
            return new FindingList { Counts = null, Items = [], Total = 0 };
        }

        var summaries = all.Where(x => !isSevere || (x.Rating.Severity >= Severity.High)).ToList();
        var matching = summaries.Where(x => (use == null) || (x.Use == use)).ToList();

        return new FindingList
        {
            Counts = Enum.GetValues<FindingUse>().ToDictionary(x => x, x => summaries.Count(s => s.Use == x)),
            Items = [.. matching.Take(take)],
            Total = matching.Count,
        };
    }

    /// <summary>The ones in the most environments first.</summary>
    public static IEnumerable<FindingSummary> Summarize(Snapshot snapshot, string? environment = null)
    {
        var findings = (snapshot.Findings ?? []).Where(x => (environment == null) || snapshot.IsUsedIn(snapshot.Find(x.Project)!, environment)).ToList();
        var affected = GetAffectedVulnerabilities(snapshot);

        return findings
            .GroupBy(FindingKey.Create)
            .Select(x => Summarize(snapshot, x.Key, [.. x], affected))
            .OrderByDescending(x => x.Environments)
            .ThenByDescending(x => x.Rating.Severity)
            .ThenByDescending(x => x.Rating.Score ?? 0)
            .ThenBy(x => x.ComponentName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Vulnerability, StringComparer.Ordinal);
    }

    /// <returns>Null when the hub has no such finding.</returns>
    public static FindingDetail? GetDetail(Snapshot snapshot, string vulnerability, string component)
    {
        var key = new FindingKey(vulnerability, component);
        var findings = (snapshot.Findings ?? []).Where(x => FindingKey.Create(x) == key).ToList();
        if (findings.Count == 0)
        {
            return null;
        }

        var affected = GetAffectedVulnerabilities(snapshot);
        var projects = GetProjects(snapshot, findings);
        var records = findings.OrderByDescending(x => x.Vulnerability.GetRating().Severity).DistinctBy(GetSource).ToList();

        return new FindingDetail
        {
            Summary = Summarize(snapshot, key, findings, affected),
            OtherNames = [.. records.SelectMany(x => x.Vulnerability.Names).Where(x => x != vulnerability).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)],
            Description = records.Select(x => x.Vulnerability.Description).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
            Containers = snapshot.CreateLinks(projects.Where(x => x.IsContainer).Concat(projects.Where(x => x.IsApplication).SelectMany(snapshot.GetContainers))),
            Applications = snapshot.CreateLinks(projects.Where(x => x.IsApplication)),
            Bundles = snapshot.CreateLinks(projects.SelectMany(snapshot.GetBundles).Where(x => x.IsActive)),
            Usage = GetUsage(snapshot, projects),
            Sources = [.. records.Select(x => new FindingSource
            {
                Plugin = x.Plugin ?? "",
                Source = x.Vulnerability.Source,
                Name = x.Vulnerability.Name,
                Rating = x.Vulnerability.GetRating(),
                Purl = x.Component.Purl,
                Analyzer = x.Analyzer,
                FoundAt = findings.Where(f => GetSource(f) == GetSource(x)).Min(f => f.FoundAt),
            })],
            NewestBuilds = [.. projects
                .DistinctBy(x => (x.IsContainer, x.Name.ToUpperInvariant()))
                .OrderBy(x => x.IsContainer)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => GetNewestBuild(snapshot, x, vulnerability, affected))],
        };
    }

    /// <summary>In which environments these builds are, and what contains them there.</summary>
    public static IReadOnlyList<UsageRow> GetUsage(Snapshot snapshot, IReadOnlyCollection<HubProject> projects) =>
        [.. projects
            .SelectMany(snapshot.GetEnvironments)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(name =>
            {
                var here = projects.Where(x => snapshot.IsUsedIn(x, name)).ToList();
                var applications = here.Where(x => x.IsApplication).ToList();

                return new UsageRow
                {
                    Environment = name,
                    Applications = snapshot.CreateLinks(applications),
                    Containers = snapshot.CreateLinks(here.Where(x => x.IsContainer).Concat(applications.SelectMany(snapshot.GetContainers).Where(x => snapshot.IsUsedIn(x, name)))),
                };
            })];

    private static (string? Plugin, string Source, string Name) GetSource(Finding finding) => (finding.Plugin, finding.Vulnerability.Source, finding.Vulnerability.Name);

    public static FindingUse GetUse(Snapshot snapshot, IReadOnlyCollection<HubProject> projects) =>
        projects.Any(snapshot.IsInUse) ? FindingUse.InUse : projects.Any(x => x.IsLatest) ? FindingUse.Newest : FindingUse.Other;

    /// <summary>The applications in use, or the containers when there is none. Those that are not in use only when nothing is.</summary>
    public static IReadOnlyList<string> GetProducts(Snapshot snapshot, IReadOnlyCollection<HubProject> projects)
    {
        var used = projects.Where(snapshot.IsInUse).ToList();
        var shown = used.Count > 0 ? used : [.. projects];
        var products = shown.Exists(x => x.IsApplication) ? shown.Where(x => x.IsApplication) : shown;
        return [.. products.Select(x => snapshot.CreateLink(x).ShortName).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
    }

    public static NewestState Summarize(IReadOnlyCollection<bool?> newest) =>
        newest.Contains(null) ? NewestState.Unknown
        : newest.All(x => x == true) ? NewestState.Affected
        : newest.Contains(true) ? NewestState.Some
        : NewestState.Free;

    private static List<HubProject> GetProjects(Snapshot snapshot, IEnumerable<Finding> findings) => [.. findings.Select(x => snapshot.Find(x.Project)!).DistinctBy(x => x.Uuid)];

    private static FindingSummary Summarize(Snapshot snapshot, FindingKey key, IReadOnlyList<Finding> findings, HashSet<(Guid Project, string Vulnerability)> affected)
    {
        var projects = GetProjects(snapshot, findings);
        var newest = projects.DistinctBy(x => (x.IsContainer, x.Name.ToUpperInvariant())).Select(x => GetNewestBuild(snapshot, x, key.Vulnerability, affected).IsAffected).ToList();
        var worst = findings.MaxBy(x => (x.Vulnerability.GetRating().Severity, x.Vulnerability.GetRating().Score ?? 0))!;

        return new FindingSummary
        {
            Vulnerability = key.Vulnerability,
            Component = key.Component,
            ComponentName = worst.Component.Name,
            ComponentVersion = worst.Component.Version,
            Rating = worst.Vulnerability.GetRating(),
            Title = findings.Select(x => x.Vulnerability.Title).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
            Environments = projects.SelectMany(snapshot.GetEnvironments).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            Products = GetProducts(snapshot, projects),
            Use = GetUse(snapshot, projects),
            Newest = Summarize(newest),
        };
    }

    // By vulnerability and not by component, because the newest build can have it in another version of the component
    private static HashSet<(Guid Project, string Vulnerability)> GetAffectedVulnerabilities(Snapshot snapshot) =>
        (snapshot.Findings ?? []).Select(x => (x.Project, x.Vulnerability.Id)).ToHashSet();

    private static NewestBuild GetNewestBuild(Snapshot snapshot, HubProject project, string vulnerability, HashSet<(Guid Project, string Vulnerability)> affected)
    {
        var newest = snapshot.GetNewest(project);

        return new NewestBuild
        {
            Name = project.Name,
            Kind = project.IsContainer ? BuildKind.Container : BuildKind.Application,
            Build = newest == null ? null : snapshot.CreateLink(newest),
            IsAffected = newest is not { IsActive: true } ? null
                : affected.Contains((newest.Uuid, vulnerability)) ? true
                : snapshot.KnowsFindings(newest) ? false
                : null,
        };
    }
}
