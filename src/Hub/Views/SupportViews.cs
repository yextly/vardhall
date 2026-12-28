using System.Runtime.InteropServices;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

/// <summary>What is one entry in the list: a release line, or a version that no line has.</summary>
internal readonly record struct SupportKey(string Product, string? Line, string? Version)
{
    public static SupportKey Create(ComponentName component, SupportMatch match) => new(match.Product.Id, match.Release?.Version, match.Release == null ? component.Version : null);
}

internal static class SupportViews
{
    // Each build with the component needs a request of its own, and the page has to come soon
    private const int MaximumSearches = 5;
    private const int MaximumBuilds = 100;

    /// <param name="snapshot">The reading.</param>
    /// <param name="report">What the support dates say about its builds.</param>
    /// <param name="use">Which builds. Null for all.</param>
    /// <param name="state">Only this one. Null for all.</param>
    /// <param name="toFix">Only what has ended or ends soon.</param>
    /// <param name="take">The longest list to return.</param>
    public static SupportList GetList(Snapshot snapshot, SupportReport report, FindingUse? use, SupportState? state, bool toFix, int take)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (!report.IsKnown)
        {
            return new SupportList { Counts = null, Items = [], Total = 0, NotCovered = 0, FromDistribution = 0 };
        }

        var summaries = GetEntries(snapshot, report)
            .GroupBy(x => x.Key, x => x.Entry)
            .Select(x => Summarize(snapshot, report, x.Key, [.. x]))
            .Where(x => (use == null) || (x.Use == use))
            .ToList();
        List<SupportSummary> matching = [.. summaries
            .Where(x => (state == null) || (x.State == state))
            .Where(x => !toFix || (x.State is SupportState.Ended or SupportState.EndsSoon))
            .OrderBy(x => x.State)
            .ThenByDescending(x => x.Environments)
            .ThenBy(x => x.LastDay ?? DateOnly.MaxValue)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Versions[0], StringComparer.Ordinal)];
        return new SupportList
        {
            Counts = Enum.GetValues<SupportState>().ToDictionary(x => x, x => summaries.Count(s => s.State == x)),
            Items = [.. matching.Take(take)],
            Total = matching.Count,
            NotCovered = Count(report.NotCovered, use),
            FromDistribution = Count(report.FromDistribution, use),
            DatesFrom = report.ConfirmedAt,
        };
    }

    /// <returns>Null when no build has it.</returns>
    public static SupportDetail? GetDetail(Snapshot snapshot, SupportReport report, SupportKey key)
    {
        ArgumentNullException.ThrowIfNull(report);

        List<(HubProject Project, ComponentName Component, SupportMatch Match)> entries = [.. GetEntries(snapshot, report).Where(x => x.Key == key).Select(x => x.Entry)];
        if (entries.Count == 0)
        {
            return null;
        }

        var release = entries[0].Match.Release;
        List<HubProject> projects = [.. entries.Select(x => x.Project).DistinctBy(x => x.Uuid)];

        return new SupportDetail
        {
            Summary = Summarize(snapshot, report, key, entries),
            Active = CreatePeriod(release?.Active),
            Extended = CreatePeriod(release?.Extended),
            IsOwn = release?.IsOwn == true,
            LatestVersion = release is { LatestVersion.Length: > 0 } ? release.LatestVersion : null,
            NotesLink = release?.NotesLink,
            Successor = FindSuccessor(entries[0].Match, report.Today),
            Components = [.. entries.Select(x => x.Component).Distinct().OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Version, StringComparer.Ordinal).Select(x => new SupportComponent(x.Name, x.Version, x.Purl))],
            Containers = snapshot.CreateLinks(projects.Where(x => x.IsContainer).Concat(projects.Where(x => x.IsApplication).SelectMany(snapshot.GetContainers))),
            Applications = snapshot.CreateLinks(projects.Where(x => x.IsApplication)),
            Clusters = snapshot.CreateLinks(projects.Where(x => x.IsCluster)),
            Bundles = snapshot.CreateLinks(projects.SelectMany(snapshot.GetBundles).Where(x => x.IsActive)),
            Usage = FindingViews.GetUsage(snapshot, projects),
            NewestBuilds = [.. GetNewest(snapshot, report, key, projects)],
        };
    }

    /// <summary>The files that contain the components of one entry, such as a program with a library inside.</summary>
    /// <returns>Null when they are not known for all of them.</returns>
    public static async Task<IReadOnlyList<ContainingFile>?> FindFilesAsync(HubReader reader, Snapshot snapshot, SupportDetail detail, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(detail);

        List<string> purls = [.. detail.Components.Select(x => x.Purl).OfType<string>().Distinct(StringComparer.Ordinal)];
        if (purls.Count > MaximumSearches)
        {
            return null;
        }

        var answers = await Task.WhenAll(purls.Select(x => reader.FindFilesAsync(snapshot, x, MaximumBuilds, cancellationToken))).ConfigureAwait(false);
        return answers.Contains(null) ? null
            : [.. answers.SelectMany(x => x!)
                .GroupBy(x => x.Path, x => snapshot.Find(x.Build), StringComparer.Ordinal)
                .Select(x => new ContainingFile(x.Key, snapshot.CreateLinks(x.OfType<HubProject>().DistinctBy(p => p.Uuid))))
                .Where(x => x.Builds.Count > 0)
                .OrderByDescending(x => x.Builds.Count)
                .ThenBy(x => x.Path, StringComparer.Ordinal)];
    }

    public static BuildSupport CreateForBuild(BuildMatches matches, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(matches);

        return new BuildSupport
        {
            Rows = [.. matches.Matches
                .Select(x => new BuildSupportRow
                {
                    Product = x.Match.Product.Id,
                    Line = x.Match.Release?.Version,
                    Name = GetName(x.Match),
                    Version = x.Component.Version,
                    State = GetState(x.Match, today),
                    LastDay = x.Match.Release?.Security.LastDay,
                    PolicyLink = x.Match.Product.PolicyLink,
                    SourceLink = x.Match.Product.SourceLink,
                })
                .Distinct()
                .OrderBy(x => x.State)
                .ThenBy(x => x.LastDay ?? DateOnly.MaxValue)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Version, StringComparer.Ordinal)],
            NotCovered = matches.NotCovered.Distinct(StringComparer.Ordinal).Count(),
        };
    }

    /// <summary>The different components in each kind of build. One is counted where it is most needed, as an entry is.</summary>
    public static IReadOnlyDictionary<FindingUse, int> CountComponents(Snapshot snapshot, IReadOnlyDictionary<Guid, BuildMatches> builds, Func<BuildMatches, IReadOnlyList<string>> get)
    {
        ArgumentNullException.ThrowIfNull(builds);

        var uses = new Dictionary<string, FindingUse>(StringComparer.Ordinal);
        foreach (var (id, matches) in builds)
        {
            var use = FindingViews.GetUse(snapshot, [snapshot.Find(id)!]);
            foreach (var component in get(matches))
            {
                ref var known = ref CollectionsMarshal.GetValueRefOrAddDefault(uses, component, out var exists);
                known = exists && (known < use) ? known : use;
            }
        }

        return uses.Values.CountBy(x => x).ToDictionary();
    }

    private static int Count(IReadOnlyDictionary<FindingUse, int> counts, FindingUse? use) => use is { } one ? counts.GetValueOrDefault(one) : counts.Values.Sum();

    private static IEnumerable<(SupportKey Key, (HubProject Project, ComponentName Component, SupportMatch Match) Entry)> GetEntries(Snapshot snapshot, SupportReport report) =>
        report.Builds.SelectMany(x => x.Value.Matches.Select(m => (SupportKey.Create(m.Component, m.Match), (snapshot.Find(x.Key)!, m.Component, m.Match))));

    private static SupportSummary Summarize(Snapshot snapshot, SupportReport report, SupportKey key, List<(HubProject Project, ComponentName Component, SupportMatch Match)> entries)
    {
        var match = entries[0].Match;
        List<HubProject> projects = [.. entries.Select(x => x.Project).DistinctBy(x => x.Uuid)];

        return new SupportSummary
        {
            Product = key.Product,
            Line = key.Line,
            Name = GetName(match),
            Versions = [.. entries.Select(x => x.Component.Version).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            State = GetState(match, report.Today),
            LastDay = match.Release?.Security.LastDay,
            Source = match.Release?.Source,
            ExtendedLastDay = match.Release?.Extended?.LastDay,
            PolicyLink = match.Product.PolicyLink,
            SourceLink = match.Product.SourceLink,
            Environments = projects.SelectMany(snapshot.GetEnvironments).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            Products = FindingViews.GetProducts(snapshot, projects),
            Use = FindingViews.GetUse(snapshot, projects),
            Newest = FindingViews.Summarize([.. GetNewest(snapshot, report, key, projects).Select(x => x.IsAffected)]),
        };
    }

    private static IEnumerable<NewestBuild> GetNewest(Snapshot snapshot, SupportReport report, SupportKey key, IEnumerable<HubProject> projects) => projects
        .DistinctBy(x => x.ProductKey)
        .OrderBy(x => x.IsContainer)
        .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
        .Select(x =>
        {
            var newest = snapshot.GetNewest(x);
            return new NewestBuild
            {
                Name = x.Name,
                Kind = Snapshot.GetKind(x),
                Build = newest == null ? null : snapshot.CreateLink(newest),
                IsAffected = (newest != null) && report.Builds.TryGetValue(newest.Uuid, out var matches) ? matches.Matches.Any(m => SupportKey.Create(m.Component, m.Match) == key) : null,
            };
        });

    private static SupportSuccessor? FindSuccessor(SupportMatch match, DateOnly today) =>
        (GetState(match, today) != SupportState.Supported)
        && (match.Product.Releases.Where(x => x.GetState(today) == SupportState.Supported).MaxBy(x => x.Security.LastDay ?? DateOnly.MaxValue) is { } release)
            ? new SupportSuccessor(GetName(match with { Release = release }), release.Security.LastDay)
            : null;

    private static SupportPeriod? CreatePeriod(SupportEnd? end) => end is { } value ? new SupportPeriod(value.LastDay, value.HasEnded) : null;

    private static SupportState GetState(SupportMatch match, DateOnly today) => match.Release?.GetState(today) ?? SupportState.NotKnown;

    // The name of a line often repeats the one of the product
    private static string GetName(SupportMatch match) =>
        match.Release is not { } release ? match.Product.Name
        : release.Name.Split(' ').Contains(match.Product.Name.Split(' ')[^1], StringComparer.OrdinalIgnoreCase) && !char.IsAsciiDigit(match.Product.Name[^1]) ? release.Name
        : $"{match.Product.Name} {release.Name}";
}
