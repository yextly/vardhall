using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

/// <summary>What the builds use of a platform and goes away.</summary>
internal static class PlatformViews
{
    /// <param name="snapshot">The reading.</param>
    /// <param name="report">What its builds use.</param>
    /// <param name="link">Which platform.</param>
    /// <param name="use">Which builds. Null for all.</param>
    /// <param name="lowest">The lowest release that somebody runs. Null when it is not known.</param>
    public static RetirementList GetList(Snapshot snapshot, SupportReport report, PlatformLink link, FindingUse? use, Version? lowest)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(link);

        if (report.Platforms.FirstOrDefault(x => x.Id == link.Id) is not { } platform)
        {
            return new RetirementList { Platform = link.Name, Counts = null, Items = [], Use = PlatformUse.NotKnown, NotListed = 0, LowestRelease = lowest?.ToString(), IsGoneKnown = false };
        }

        List<(RetirementSummary Summary, Milestone? Retired)> items = [.. report.Builds
            .SelectMany(x => x.Value.Retirements.Where(r => r.Platform == platform.Id).Select(r => (Retirement: r, Project: snapshot.Find(x.Key)!)))
            .GroupBy(x => x.Retirement, x => x.Project)
            .Select(x => (Summary: Summarize(snapshot, report, x.Key, [.. x], lowest), x.Key.Retired))
            .Where(x => (use == null) || (x.Summary.Use == use))
            .OrderBy(x => x.Summary.Entry.State)
            .ThenBy(x => x.Retired?.Day)
            .ThenBy(x => x.Retired?.Release)
            .ThenByDescending(x => x.Summary.Environments)
            .ThenBy(x => x.Summary.Entry.Name, StringComparer.Ordinal)];
        var notListed = SupportViews.CountComponents(snapshot, report.Builds, x => [.. x.OtherParts.Where(p => p.StartsWith(platform.Prefix, StringComparison.OrdinalIgnoreCase))]);

        return new RetirementList
        {
            Platform = platform.Name,
            Counts = Enum.GetValues<RetirementState>().ToDictionary(x => x, x => items.Count(i => i.Summary.Entry.State == x)),
            Items = [.. items.Select(x => x.Summary)],
            Use = FindUse(snapshot, report, platform, use),
            NotListed = use is { } one ? notListed.GetValueOrDefault(one) : notListed.Values.Sum(),
            LowestRelease = lowest?.ToString(),
            IsGoneKnown = (lowest != null) || platform.Retirements.All(x => x.Retired?.Release == null),
        };
    }

    /// <param name="matches">What the build uses.</param>
    /// <param name="platforms">All the known ones.</param>
    /// <param name="findLowest">The lowest release of a platform that somebody runs.</param>
    /// <param name="today">In UTC.</param>
    /// <returns>Only those with something that goes away.</returns>
    public static IReadOnlyList<BuildPlatform> CreateForBuild(BuildMatches matches, IReadOnlyList<Platform> platforms, Func<string, Version?> findLowest, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(matches);
        return [.. platforms
            .Select(p => new BuildPlatform(p.Name, [.. matches.Retirements.Where(x => x.Platform == p.Id).Select(x => CreateEntry(x, findLowest(p.Id), today)).OrderBy(x => x.State).ThenBy(x => x.Name, StringComparer.Ordinal)]))
            .Where(x => x.Entries.Count > 0)];
    }

    // Not from the counts: they have a part that several builds use only once, where it matters most
    private static PlatformUse FindUse(Snapshot snapshot, SupportReport report, Platform platform, FindingUse? use)
    {
        List<HubProject> builds = [.. report.Builds.Where(x => HasPart(x.Value, platform)).Select(x => snapshot.Find(x.Key)!)];
        return builds.Exists(x => (use == null) || (FindingViews.GetUse(snapshot, [x]) == use)) ? PlatformUse.Found
            : builds.Count > 0 ? PlatformUse.OnlyInOthers
            : report.IsComplete ? PlatformUse.Nowhere
            : PlatformUse.NotKnown;
    }

    // A part that is also a product with dates is only in the matches
    private static bool HasPart(BuildMatches matches, Platform platform) =>
        matches.Retirements.Any(x => x.Platform == platform.Id)
        || matches.OtherParts.Any(x => x.StartsWith(platform.Prefix, StringComparison.OrdinalIgnoreCase))
        || matches.Matches.Any(x => x.Component.Key.StartsWith(platform.Prefix, StringComparison.OrdinalIgnoreCase));

    private static RetirementSummary Summarize(Snapshot snapshot, SupportReport report, Retirement retirement, List<HubProject> projects, Version? lowest) => new()
    {
        Entry = CreateEntry(retirement, lowest, report.Today),
        Environments = projects.SelectMany(snapshot.GetEnvironments).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
        Products = FindingViews.GetProducts(snapshot, projects),
        Use = FindingViews.GetUse(snapshot, projects),
        Newest = FindingViews.Summarize([.. projects
            .DistinctBy(x => x.ProductKey)
            .Select(x => snapshot.GetNewest(x) is { } newest && report.Builds.TryGetValue(newest.Uuid, out var matches) ? matches.Retirements.Contains(retirement) : (bool?)null)]),
    };

    private static RetirementEntry CreateEntry(Retirement retirement, Version? lowest, DateOnly today) => new()
    {
        Name = retirement.Name,
        // The name of the component, which every inventory can search
        Search = Uri.UnescapeDataString(retirement.Purl.Split('/')[^1].Split('@')[0]),
        State = retirement.Retired is not { } end ? RetirementState.Deprecated
            : !retirement.IsOnlyPossible && end.HasPassed(lowest, today) ? RetirementState.Gone
            : RetirementState.Leaving,
        IsOnlyPossible = retirement.IsOnlyPossible,
        Deprecated = CreateMilestone(retirement.Deprecated),
        Retired = CreateMilestone(retirement.Retired),
        Replacement = retirement.Replacement.Length == 0 ? null : retirement.Replacement,
        ReplacementSince = CreateMilestone(retirement.ReplacementSince),
        Link = retirement.Link,
    };

    private static MilestoneEntry? CreateMilestone(Milestone? milestone) =>
        milestone?.Day is { } day ? new MilestoneEntry(day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), IsDay: true)
        : milestone?.Release is { } release ? new MilestoneEntry(release.ToString(), IsDay: false)
        : null;
}
