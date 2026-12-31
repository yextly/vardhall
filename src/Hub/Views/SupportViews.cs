using System.Runtime.InteropServices;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Decisions;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;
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
    /// <param name="exceptions">The ones that count now.</param>
    /// <param name="use">Which builds. Null for all.</param>
    /// <param name="state">Only this one, without the tolerated ones. Null for all.</param>
    /// <param name="toFix">Only what has ended or ends soon, without the tolerated ones.</param>
    /// <param name="isTolerated">Only the tolerated ones.</param>
    /// <param name="take">The longest list to return.</param>
    public static SupportList GetList(Snapshot snapshot, SupportReport report, IReadOnlyList<SupportException> exceptions, FindingUse? use, SupportState? state, bool toFix, bool isTolerated, int take)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (!report.IsKnown)
        {
            return new SupportList { Counts = null, Items = [], Total = 0, NotCovered = 0, FromDistribution = 0 };
        }

        var summaries = GetEntries(snapshot, report)
            .GroupBy(x => x.Key, x => x.Entry)
            .SelectMany(x => Split(snapshot, report, x.Key, [.. x], exceptions))
            .Where(x => (use == null) || (x.Use == use))
            .ToList();
        List<SupportSummary> matching = [.. summaries
            .Where(x => (state == null) || ((x.State == state) && (x.Tolerated == null)))
            .Where(x => !toFix || ((x.State is SupportState.Ended or SupportState.EndsSoon) && (x.Tolerated == null)))
            .Where(x => !isTolerated || (x.Tolerated != null))
            .OrderBy(x => x.State)
            .ThenByDescending(x => x.Environments)
            .ThenBy(x => x.LastDay ?? DateOnly.MaxValue)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Versions[0], StringComparer.Ordinal)];
        return new SupportList
        {
            Counts = Enum.GetValues<SupportState>().ToDictionary(x => x, x => summaries.Count(s => (s.State == x) && (s.Tolerated == null))),
            Tolerated = summaries.Count(x => x.Tolerated != null),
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
            Successor = FindSuccessor(entries[0].Match, report),
            Components = [.. entries.Select(x => x.Component).Distinct().OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Version, StringComparer.Ordinal).Select(x => new SupportComponent(x.Name, x.Version, x.Purl))],
            Containers = snapshot.CreateLinks(projects.Where(x => x.IsContainer).Concat(projects.Where(x => x.IsApplication).SelectMany(snapshot.GetContainers))),
            Applications = snapshot.CreateLinks(projects.Where(x => x.IsApplication)),
            Clusters = snapshot.CreateLinks(projects.Where(x => x.IsCluster)),
            Vms = snapshot.CreateLinks(projects.Where(x => x.IsVm)),
            OnVms = projects.Exists(x => !x.IsVm && snapshot.GetEnvironments(x).Any(snapshot.Usage.IsVm)),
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

    /// <param name="snapshot">The reading.</param>
    /// <param name="project">The build.</param>
    /// <param name="matches">Its components with support dates.</param>
    /// <param name="exceptions">The ones that count now.</param>
    /// <param name="today">In UTC.</param>
    /// <param name="soonDays">So many days before its last day, the support of something ends soon.</param>
    public static BuildSupport CreateForBuild(Snapshot snapshot, HubProject project, BuildMatches matches, IReadOnlyList<SupportException> exceptions, DateOnly today, int soonDays)
    {
        ArgumentNullException.ThrowIfNull(matches);

        return new BuildSupport
        {
            Rows = [.. matches.Matches
                .DistinctBy(x => SupportKey.Create(x.Component, x.Match) with { Version = x.Component.Version })
                .Select(x => AddExceptions(snapshot, project, exceptions, new BuildSupportRow
                {
                    Product = x.Match.Product.Id,
                    Line = x.Match.Release?.Version,
                    Name = GetName(x.Match),
                    Version = x.Component.Version,
                    State = GetState(x.Match, today, soonDays),
                    LastDay = x.Match.Release?.Security.LastDay,
                    PolicyLink = x.Match.Product.PolicyLink,
                    SourceLink = x.Match.Product.SourceLink,
                }))
                .OrderBy(x => x.State)
                .ThenBy(x => x.LastDay ?? DateOnly.MaxValue)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Version, StringComparer.Ordinal)],
            NotCovered = matches.NotCovered.Distinct(StringComparer.Ordinal).Count(),
        };
    }

    // The page is about where the build runs. So the newest one can be tolerated here, while the list keeps it open for the next delivery
    private static BuildSupportRow AddExceptions(Snapshot snapshot, HubProject project, IReadOnlyList<SupportException> exceptions, BuildSupportRow row)
    {
        var mine = row.State is SupportState.Ended or SupportState.EndsSoon ? exceptions.Where(x => (x.Product == row.Product) && (x.Line == row.Line)).ToList() : [];
        var (active, covered) = ExceptionRules.FindCover(snapshot, project, mine);
        if (active.Count == 0)
        {
            return row;
        }

        List<string> open = active.Any(x => x.IsEverywhere) ? [] : [.. snapshot.GetEnvironments(project).Except(covered, StringComparer.Ordinal)];
        if (open.Count > 0)
        {
            return row with { OpenIn = open };
        }

        var first = active.MinBy(ExceptionRules.GetLastDay)!;
        return row with { Tolerated = new ExceptionMark(first.Cause, ExceptionRules.GetLastDay(first)), IsOpenForNext = !project.IsVm && snapshot.IsNewest(project) && !active.Any(x => x.IsEverywhere) };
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

    /// <summary>The release lines that at least one build has, so they have a page.</summary>
    public static IReadOnlySet<(string Product, string Line)> GetLines(Snapshot snapshot, SupportReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        return GetEntries(snapshot, report).Where(x => x.Key.Line != null).Select(x => (x.Key.Product, x.Key.Line!)).ToHashSet();
    }

    /// <summary>The release lines in the newest build of a product. The next delivery brings them.</summary>
    public static IReadOnlySet<(string Product, string Line)> GetLinesOfNewest(Snapshot snapshot, SupportReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        return GetEntries(snapshot, report).Where(x => (x.Key.Line != null) && snapshot.IsNewest(x.Entry.Project)).Select(x => (x.Key.Product, x.Key.Line!)).ToHashSet();
    }

    /// <summary>In which environments a release line runs. Without the lines that nothing runs.</summary>
    public static ILookup<(string Product, string Line), string> GetEnvironments(Snapshot snapshot, SupportReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        return GetEntries(snapshot, report)
            .Where(x => x.Key.Line != null)
            .SelectMany(x => snapshot.GetEnvironments(x.Entry.Project).Select(e => (Key: (x.Key.Product, Line: x.Key.Line!), Environment: e)))
            .Distinct()
            .ToLookup(x => x.Key, x => x.Environment);
    }

    /// <summary>Where the exceptions count for each build with their release lines.</summary>
    /// <param name="snapshot">The reading.</param>
    /// <param name="report">What the support dates say about its builds.</param>
    /// <param name="exceptions">The ones that count now.</param>
    public static IReadOnlyList<(HubProject Project, Cover Cover)> FindCovers(Snapshot snapshot, SupportReport report, IReadOnlyList<SupportException> exceptions)
    {
        ArgumentNullException.ThrowIfNull(report);

        var byLine = exceptions.ToLookup(x => (x.Product, (string?)x.Line));
        return [.. GetEntries(snapshot, report)
            .Select(x => (Line: (x.Key.Product, x.Key.Line), x.Entry.Project))
            .Where(x => byLine.Contains(x.Line))
            .Distinct()
            .Select(x => (x.Project, ExceptionRules.FindCover(snapshot, x.Project, [.. byLine[x.Line]])))];
    }

    // What has an exception, and what is still open. The same build can be in both, when it runs in two environments
    private static IEnumerable<SupportSummary> Split(Snapshot snapshot, SupportReport report, SupportKey key, List<(HubProject Project, ComponentName Component, SupportMatch Match)> entries, IReadOnlyList<SupportException> exceptions)
    {
        var active = exceptions.Where(x => (x.Product == key.Product) && (x.Line == key.Line)).ToList();
        if ((active.Count == 0) || (GetState(entries[0].Match, report) is not (SupportState.Ended or SupportState.EndsSoon)))
        {
            yield return Summarize(snapshot, report, key, entries);
            yield break;
        }

        var everywhere = active.Exists(x => x.IsEverywhere);
        var covers = entries.Select(x => x.Project).DistinctBy(x => x.Uuid).ToDictionary(x => x.Uuid, x => ExceptionRules.FindCover(snapshot, x, active));

        var tolerated = everywhere ? entries : entries.FindAll(x => covers[x.Project.Uuid].Places.Count > 0);
        if (tolerated.Count > 0)
        {
            var counting = tolerated.SelectMany(x => covers[x.Project.Uuid].Exceptions).MinBy(ExceptionRules.GetLastDay)!;
            yield return Summarize(snapshot, report, key, tolerated, x => covers[x.Uuid].Places) with { Tolerated = new ExceptionMark(counting.Cause, ExceptionRules.GetLastDay(counting)) };
        }

        // The newest build stays open, because the next delivery would bring it to the others. A VM is not delivered
        var open = everywhere ? [] : entries.FindAll(x => (!x.Project.IsVm && snapshot.IsNewest(x.Project)) || !snapshot.IsLinked(x.Project) || (covers[x.Project.Uuid].Places.Count < snapshot.GetEnvironments(x.Project).Count));
        if (open.Count > 0)
        {
            yield return Summarize(snapshot, report, key, open, x => snapshot.GetEnvironments(x).Except(covers[x.Uuid].Places, StringComparer.Ordinal));
        }
    }

    /// <param name="snapshot">The reading.</param>
    /// <param name="report">What the support dates say about its builds.</param>
    /// <param name="key">The entry.</param>
    /// <param name="entries">The components of it.</param>
    /// <param name="getPlaces">The places of a build that count. Null for all.</param>
    private static SupportSummary Summarize(Snapshot snapshot, SupportReport report, SupportKey key, List<(HubProject Project, ComponentName Component, SupportMatch Match)> entries, Func<HubProject, IEnumerable<string>>? getPlaces = null)
    {
        var match = entries[0].Match;
        List<HubProject> projects = [.. entries.Select(x => x.Project).DistinctBy(x => x.Uuid)];
        getPlaces ??= snapshot.GetEnvironments;
        var used = projects.FindAll(x => snapshot.IsInUse(x, getPlaces(x)));

        return new SupportSummary
        {
            Product = key.Product,
            Line = key.Line,
            Name = GetName(match),
            Versions = [.. entries.Select(x => x.Component.Version).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            State = GetState(match, report),
            LastDay = match.Release?.Security.LastDay,
            Source = match.Release?.Source,
            ExtendedLastDay = match.Release?.Extended?.LastDay,
            PolicyLink = match.Product.PolicyLink,
            SourceLink = match.Product.SourceLink,
            Environments = snapshot.LeaveOutVms(used.SelectMany(getPlaces)).Count,
            Products = FindingViews.GetProducts(snapshot, used.Count > 0 ? used : projects),
            Use = used.Count > 0 ? FindingUse.InUse : projects.Exists(snapshot.IsNewest) ? FindingUse.Newest : FindingUse.Other,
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

    private static SupportSuccessor? FindSuccessor(SupportMatch match, SupportReport report) =>
        (GetState(match, report) != SupportState.Supported)
        && (match.Product.Releases.Where(x => x.GetState(report.Today, report.SoonDays) == SupportState.Supported).MaxBy(x => x.Security.LastDay ?? DateOnly.MaxValue) is { } release)
            ? new SupportSuccessor(GetName(match with { Release = release }), release.Security.LastDay)
            : null;

    private static SupportPeriod? CreatePeriod(SupportEnd? end) => end is { } value ? new SupportPeriod(value.LastDay, value.HasEnded) : null;

    public static SupportState GetState(SupportMatch match, SupportReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        return GetState(match, report.Today, report.SoonDays);
    }

    public static SupportState GetState(SupportMatch match, DateOnly today, int soonDays) => match.Release?.GetState(today, soonDays) ?? SupportState.NotKnown;

    // The name of a line often repeats the one of the product
    private static string GetName(SupportMatch match) =>
        match.Release is not { } release ? match.Product.Name
        : release.Name.Split(' ').Contains(match.Product.Name.Split(' ')[^1], StringComparer.OrdinalIgnoreCase) && !char.IsAsciiDigit(match.Product.Name[^1]) ? release.Name
        : $"{match.Product.Name} {release.Name}";
}
