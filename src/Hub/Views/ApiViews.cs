using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

/// <summary>The APIs of Kubernetes that go away.</summary>
internal static class ApiViews
{
    /// <param name="snapshot">The reading.</param>
    /// <param name="report">What its builds use.</param>
    /// <param name="use">Which builds. Null for all.</param>
    /// <param name="lowest">The lowest release that somebody runs. Null when nobody said it.</param>
    public static ApiList GetList(Snapshot snapshot, SupportReport report, FindingUse? use, Version? lowest)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (!report.AreApisKnown)
        {
            return new ApiList { Counts = null, Items = [], NotListed = 0, LowestRelease = lowest?.ToString() };
        }

        List<ApiSummary> items = [.. report.Builds
            .SelectMany(x => x.Value.Apis.Select(api => (Api: api, Project: snapshot.Find(x.Key)!)))
            .GroupBy(x => x.Api, x => x.Project)
            .Select(x => Summarize(snapshot, report, x.Key, [.. x], lowest))
            .Where(x => (use == null) || (x.Use == use))
            .OrderBy(x => x.Entry.State)
            .ThenBy(x => x.Entry.RemovedIn == null ? null : Version.Parse(x.Entry.RemovedIn))
            .ThenByDescending(x => x.Environments)
            .ThenBy(x => x.Entry.Name, StringComparer.Ordinal)];
        var notListed = SupportViews.CountComponents(snapshot, report.Builds, x => x.OtherApis);

        return new ApiList
        {
            Counts = Enum.GetValues<ApiState>().ToDictionary(x => x, x => items.Count(i => i.Entry.State == x)),
            Items = items,
            NotListed = use is { } one ? notListed.GetValueOrDefault(one) : notListed.Values.Sum(),
            LowestRelease = lowest?.ToString(),
        };
    }

    public static IReadOnlyList<ApiEntry> CreateForBuild(BuildMatches matches, Version? lowest)
    {
        ArgumentNullException.ThrowIfNull(matches);
        return [.. matches.Apis.Select(x => CreateEntry(x, lowest)).OrderBy(x => x.State).ThenBy(x => x.Name, StringComparer.Ordinal)];
    }

    private static ApiSummary Summarize(Snapshot snapshot, SupportReport report, DeprecatedApi api, List<HubProject> projects, Version? lowest) => new()
    {
        Entry = CreateEntry(api, lowest),
        Environments = projects.SelectMany(snapshot.GetEnvironments).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
        Products = FindingViews.GetProducts(snapshot, projects),
        Use = FindingViews.GetUse(snapshot, projects),
        Newest = FindingViews.Summarize([.. projects
            .DistinctBy(x => (x.IsContainer, x.Name.ToUpperInvariant()))
            .Select(x => snapshot.GetNewest(x) is { } newest && report.Builds.TryGetValue(newest.Uuid, out var matches) ? matches.Apis.Contains(api) : (bool?)null)]),
    };

    private static ApiEntry CreateEntry(DeprecatedApi api, Version? lowest) => new()
    {
        Name = api.Name,
        Kind = api.Kind,
        State = api.GetState(lowest),
        DeprecatedIn = api.DeprecatedIn?.ToString(),
        RemovedIn = api.RemovedIn?.ToString(),
        Replacement = api.Replacement.Length == 0 ? null : api.Replacement,
        ReplacementSince = api.ReplacementSince?.ToString(),
    };
}
