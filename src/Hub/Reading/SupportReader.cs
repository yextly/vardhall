using System.Collections.Concurrent;
using System.Globalization;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Views;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>What the plugins said about support, in one reading.</summary>
/// <param name="Answers">One for each plugin with support dates that ever answered.</param>
/// <param name="Platforms">Those that ever answered.</param>
/// <param name="ConfirmedAt">The oldest of them. Null when there is none.</param>
/// <param name="Problems">What is missing or old in the support dates, in words for the reader of a page.</param>
/// <param name="PlatformProblems">The same for each platform, with its id.</param>
internal sealed record SupportReading(IReadOnlyList<SupportAnswer> Answers, IReadOnlyList<Platform> Platforms, DateTimeOffset? ConfirmedAt, IReadOnlyList<Problem> Problems, IReadOnlyList<(string Platform, Problem Problem)> PlatformProblems);

/// <summary>What the support dates say about one build.</summary>
/// <param name="Matches">Each component that is a product with dates.</param>
/// <param name="NotCovered">The components that nobody publishes dates for.</param>
/// <param name="FromDistribution">The packages that their operating system looks after.</param>
/// <param name="Retirements">What it uses of a platform and goes away.</param>
/// <param name="OtherParts">The parts of a platform that nobody says this of.</param>
internal sealed record BuildMatches(IReadOnlyList<(ComponentName Component, SupportMatch Match)> Matches, IReadOnlyList<string> NotCovered, IReadOnlyList<string> FromDistribution, IReadOnlyList<Retirement> Retirements, IReadOnlyList<string> OtherParts)
{
    /// <summary>Null when the SBOM names none.</summary>
    public ComponentName? OperatingSystem { get; init; }
}

/// <param name="IsKnown">Whether there are any support dates.</param>
/// <param name="Platforms">Those that something is known about.</param>
/// <param name="Builds">The builds that were compared.</param>
/// <param name="IsComplete">Whether that is every build with an SBOM.</param>
/// <param name="Today">What the states are calculated for.</param>
/// <param name="SoonDays">So many days before its last day, the support of something ends soon.</param>
/// <param name="NotCovered">How many different components nobody publishes dates for.</param>
/// <param name="FromDistribution">How many different packages their operating system looks after.</param>
/// <param name="ConfirmedAt">When the oldest published dates were confirmed.</param>
/// <param name="Problems">What is missing or old in the support dates and in the builds, in words for the reader of a page.</param>
/// <param name="BuildProblems">Those that every page has, also the one of a platform.</param>
/// <param name="PlatformProblems">Those of the platforms, with their ids.</param>
internal sealed record SupportReport(bool IsKnown, IReadOnlyList<Platform> Platforms, IReadOnlyDictionary<Guid, BuildMatches> Builds, bool IsComplete, IReadOnlyDictionary<FindingUse, int> NotCovered, IReadOnlyDictionary<FindingUse, int> FromDistribution, DateOnly Today, int SoonDays, DateTimeOffset? ConfirmedAt, IReadOnlyList<Problem> Problems, IReadOnlyList<Problem> BuildProblems, IReadOnlyList<(string Platform, Problem Problem)> PlatformProblems)
{
    /// <summary>Whether what is missing here is only what the environments run and the hub has no entry for. <see cref="MissingBuilds"/> knows where that is, so the other places are known.</summary>
    public required bool IsCertain { get; init; }

    /// <summary>What is missing or old in the support dates only.</summary>
    public required IReadOnlyList<Problem> DateProblems { get; init; }

    /// <summary>The builds that were not compared, with the cause when their content could not be read.</summary>
    public required IReadOnlyDictionary<Guid, string?> Unread { get; init; }

    /// <summary>Why builds are missing here, in words for the reader of a page.</summary>
    /// <param name="snapshot">The reading.</param>
    /// <param name="builds">Only these.</param>
    public IReadOnlyList<Problem> DescribeUnread(Snapshot snapshot, IReadOnlySet<Guid> builds) => SupportReader.DescribeUnread(snapshot, [.. Unread.Where(x => builds.Contains(x.Key))]);

    public IEnumerable<Problem> GetProblems(string platform) => PlatformProblems.Where(x => x.Platform == platform).Select(x => x.Problem).Concat(BuildProblems);
}

/// <summary>Compares the components of the builds with the support dates. No plugin learns what is in use.</summary>
internal sealed class SupportReader(HubReader reader, SupportSettings settings, TimeProvider clock, IHostApplicationLifetime lifetime)
{
    /// <summary>The first time, thousands of SBOMs have to be read. A page shows what is there after this time. A test makes it longer.</summary>
    public TimeSpan LongestWait { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The page of one build has more to show than the dates.</summary>
    public static readonly TimeSpan ShortWait = TimeSpan.FromSeconds(1);

    // More would slow down Dependency-Track for everybody else
    private const int MaximumReads = 4;

    private const string StillReading = "The support dates are still being read. Open this page again in a moment.";

    private readonly Lock _lock = new();
    private Comparison? _comparison;
    private Work? _work;

    /// <summary>Only the dates, for the page of one build.</summary>
    /// <returns>Null when there are none. With what is missing or old in them.</returns>
    public async Task<(SupportCalendar? Calendar, IReadOnlyList<Problem> Problems)> GetCalendarAsync(Snapshot snapshot, InstanceLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(limits);

        var work = GetWork(snapshot);
        try
        {
            var comparison = await work.Comparison.WaitAsync(ShortWait, cancellationToken).ConfigureAwait(false);
            return (comparison?.Calendar, CreateAllProblems(work, limits));
        }
        catch (TimeoutException)
        {
            return (null, CreateAllProblems(work, limits));
        }
    }

    /// <summary>The lowest release of a platform that somebody runs. Null when it is not known.</summary>
    public Version? FindLowestRelease(string platform, Snapshot snapshot) => platform == KubernetesRelease.Platform ? KubernetesRelease.FindLowest(snapshot, settings.LowestKubernetes) : null;

    public DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public static BuildMatches Compare(SupportCalendar calendar, IEnumerable<BuildComponent> components)
    {
        ArgumentNullException.ThrowIfNull(calendar);

        var matches = new List<(ComponentName, SupportMatch)>();
        var (notCovered, fromDistribution) = (new List<string>(), new List<string>());
        var (retirements, otherParts) = (new List<Retirement>(), new List<string>());
        ComponentName? operatingSystem = null;
        foreach (var component in components.Where(x => !x.IsFile).DistinctBy(x => (x.Name, x.Cpe, x.IsOperatingSystem)))
        {
            operatingSystem ??= component.IsOperatingSystem ? component.Name : null;
            if (calendar.IsOfPlatform(component.Name))
            {
                List<Retirement> removed = [.. calendar.FindRetirements(component.Name)];
                // The prefix of a platform can include products, and their dates still count
                var products = SupportKeys.IsFromDistribution(component) ? calendar.FindOwn(component) : calendar.Find(component);
                retirements.AddRange(removed);
                matches.AddRange(products.Select(x => (component.Name, x)));
                if ((removed.Count == 0) && (products.Count == 0))
                {
                    otherParts.Add(component.Name.Key);
                }

                continue;
            }

            if (SupportKeys.IsFromDistribution(component))
            {
                var own = calendar.FindOwn(component);
                if (own.Count > 0)
                {
                    matches.AddRange(own.Select(x => (component.Name, x)));
                    continue;
                }

                fromDistribution.Add(component.Name.Key);
                continue;
            }

            var found = calendar.Find(component);
            matches.AddRange(found.Select(x => (component.Name, x)));
            if (found.Count == 0)
            {
                notCovered.Add(component.Name.Key);
            }
        }

        return new BuildMatches(matches, notCovered, fromDistribution, [.. retirements.Distinct()], otherParts) { OperatingSystem = operatingSystem };
    }

    public Task<SupportReport> GetAsync(Snapshot snapshot, InstanceLimits limits, CancellationToken cancellationToken) => GetAsync(snapshot, limits, LongestWait, cancellationToken);

    /// <param name="snapshot">The reading.</param>
    /// <param name="limits">From when on something is old, or ends soon.</param>
    /// <param name="longestWait">After this time, the answer is what is there.</param>
    /// <param name="cancellationToken">Ends the request.</param>
    public async Task<SupportReport> GetAsync(Snapshot snapshot, InstanceLimits limits, TimeSpan longestWait, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(limits);

        var work = GetWork(snapshot);
        Task reading;
        lock (_lock)
        {
            // What failed for a moment is tried again
            if ((work.Reading == null) || (work.Reading.IsCompleted && !work.Failures.IsEmpty && (clock.GetUtcNow() - work.EndedAt >= HubReader.IncompleteLifetime)))
            {
                Start(work);
            }

            reading = work.Reading!;
        }

        try
        {
            await reading.WaitAsync(longestWait, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // It goes on, and the page says what is missing
        }

        return CreateReport(work, limits);
    }

    private Work GetWork(Snapshot snapshot)
    {
        lock (_lock)
        {
            if (_work is { } current && (current.Snapshot == snapshot))
            {
                return current;
            }

            var work = new Work(snapshot, PrepareAsync(snapshot));
            // A request can be late, and must not stop the reading of a newer one
            if (_work is { } newer && (newer.Snapshot.ReadAt > snapshot.ReadAt))
            {
                return work;
            }

            // What it compared so far is kept, and the new one goes on with the rest
            var previous = _work;
            var isReading = previous?.Reading is { IsCompleted: false };
            previous?.Stop();
            _work = work;
            if (isReading)
            {
                Start(work);
            }

            return work;
        }
    }

    // Inside the lock
    private void Start(Work work)
    {
        work.Failures.Clear();
        work.Reading = Task.Run(() => ReadAsync(work), CancellationToken.None);
    }

    private async Task<Comparison?> PrepareAsync(Snapshot snapshot)
    {
        // Otherwise it could run inside the lock
        await Task.Yield();
        var reading = await snapshot.Support.ConfigureAwait(false);
        // The operating system of a VM comes from here too, also without any dates
        if ((reading.Answers.Count == 0) && (reading.Platforms.Count == 0) && (settings.Products.Count == 0) && !snapshot.Projects.Any(x => x.IsVm))
        {
            return null;
        }

        // The dates change once a day at most. What was compared with the same ones stays true
        var stamp = string.Join(',', reading.Answers.Select(x => x.Stamp).Concat(reading.Platforms.Select(x => $"{x.Id}:{x.Stamp}")));
        lock (_lock)
        {
            return _comparison?.Stamp == stamp ? _comparison : _comparison = new Comparison(stamp, new SupportCalendar(reading.Answers.SelectMany(x => x.Products), settings.Products, reading.Platforms));
        }
    }

    private async Task ReadAsync(Work work)
    {
        if (await work.Comparison.ConfigureAwait(false) is not { } comparison)
        {
            return;
        }

        // Those in use first, because a page can come before the end
        var missing = work.Builds.Where(x => !comparison.Builds.ContainsKey(GetKey(x))).OrderByDescending(work.Snapshot.IsInUse).ToList();
        var options = new ParallelOptions { MaxDegreeOfParallelism = MaximumReads, CancellationToken = lifetime.ApplicationStopping };
        await Parallel.ForEachAsync(missing, options, async (project, token) =>
        {
            if (work.IsStopped)
            {
                return;
            }

            try
            {
                var matches = Compare(comparison.Calendar, await reader.ReadComponentsAsync(work.Snapshot, project, token).ConfigureAwait(false));
                comparison.Builds[GetKey(project)] = matches with { NotCovered = comparison.Share(matches.NotCovered), FromDistribution = comparison.Share(matches.FromDistribution), OtherParts = comparison.Share(matches.OtherParts) };
            }
            catch (PluginFailureException ex)
            {
                work.Failures[project.Uuid] = ex.Message;
            }
        }).ConfigureAwait(false);
        work.EndedAt = clock.GetUtcNow();
    }

    private SupportReport CreateReport(Work work, InstanceLimits limits)
    {
        // It can end while this runs
        var isCompared = work.Comparison.IsCompletedSuccessfully;
        var comparison = isCompared ? work.Comparison.Result : null;
        List<Problem> problems = isCompared ? [] : [new(StillReading)];
        var builds = new Dictionary<Guid, BuildMatches>();
        var isCertain = isCompared;
        // Without the dates, nothing was read yet
        List<KeyValuePair<Guid, string?>> unread = isCompared ? [] : [.. work.Builds.Select(x => KeyValuePair.Create(x.Uuid, (string?)null))];

        if (comparison != null)
        {
            foreach (var project in work.Builds)
            {
                if (comparison.Builds.TryGetValue(GetKey(project), out var matches))
                {
                    builds.Add(project.Uuid, matches);
                }
            }

            unread = [.. work.Builds.Where(x => !builds.ContainsKey(x.Uuid)).Select(x => KeyValuePair.Create(x.Uuid, work.Failures.GetValueOrDefault(x.Uuid)))];
            var empty = work.Snapshot.Projects.Where(x => !x.IsBundle && !Snapshot.HasSbom(x) && work.Snapshot.IsInUse(x)).ToList();
            isCertain = (empty.Count == 0) && (builds.Count == work.Builds.Count);
            // A failed upload leaves an entry, and then a build can be in both lists
            var known = empty.Select(work.Snapshot.CreateLink).Select(x => (x.Kind, BundleLinks.GetKey(x.Name, x.Version))).ToHashSet();
            var withoutSbom = empty.Count + MissingBuilds.Find(work.Snapshot)
                .Where(x => x.Environments.Count > 0)
                .Select(x => x.Build)
                .Count(x => !known.Contains((x.Kind, BundleLinks.GetKey(x.Name, x.Version))));
            if (withoutSbom > 0)
            {
                problems.Add(new($"{Text.Count(withoutSbom, "build")} in use {(withoutSbom == 1 ? "has" : "have")} no SBOM, so nothing is known about what {(withoutSbom == 1 ? "it contains" : "they contain")}."));
            }

            problems.AddRange(DescribeUnread(work.Snapshot, unread));
        }

        // Nothing was compared, and that is not the same as nothing was found
        var isKnown = (comparison != null) && ((builds.Count > 0) || (work.Builds.Count == 0));
        var (notCovered, fromDistribution) = work.Count(builds);
        var dateProblems = CreateDateProblems(work, limits);
        return new SupportReport(isKnown && (comparison!.Calendar.Products.Count > 0), isKnown ? comparison!.Calendar.Platforms : [], builds, builds.Count == work.Builds.Count, notCovered, fromDistribution, Today, limits.SupportEndsSoonDays, GetReading(work)?.ConfirmedAt, [.. dateProblems, .. problems], problems, CreatePlatformProblems(work, limits))
        {
            IsCertain = isCertain && (dateProblems.Count == 0),
            DateProblems = dateProblems,
            Unread = unread.ToDictionary(),
        };
    }

    public static IReadOnlyList<Problem> DescribeUnread(Snapshot snapshot, IReadOnlyCollection<KeyValuePair<Guid, string?>> builds)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(builds);

        List<Problem> problems = [];
        var failed = builds.Where(x => x.Value != null).ToList();
        if (failed.Count > 0)
        {
            var names = Text.List(failed.Select(x => snapshot.CreateLink(snapshot.Find(x.Key)!)).Select(x => $"{x.ShortName} {x.Version}".TrimEnd()));
            problems.Add(new($"The content of {names} could not be read, so what it contains is missing here. Vardhall tries again by itself when somebody opens this page later.", string.Join(' ', failed.Select(x => x.Value).Distinct())));
        }

        if (builds.Count > failed.Count)
        {
            problems.Add(new($"The content of {Text.Count(builds.Count - failed.Count, "build")} is still being read, so it is missing here. Open this page again in a moment."));
        }

        return problems;
    }

    private static SupportReading? GetReading(Work work) => work.Snapshot.Support.IsCompletedSuccessfully ? work.Snapshot.Support.Result : null;

    // For the page of one build, which shows the dates and the platforms
    private List<Problem> CreateAllProblems(Work work, InstanceLimits limits) =>
        work.Comparison.IsCompletedSuccessfully ? [.. CreateDateProblems(work, limits), .. CreatePlatformProblems(work, limits).Select(x => x.Problem)] : [new(StillReading)];

    private List<Problem> CreateDateProblems(Work work, InstanceLimits limits)
    {
        if (GetReading(work) is not { } reading || !work.Comparison.IsCompletedSuccessfully)
        {
            return [];
        }

        var problems = reading.Problems.ToList();
        if (problems.TrueForAll(x => x.IsLeftOut) && (reading.ConfirmedAt is { } time) && (clock.GetUtcNow() - time > limits.SupportDataAge))
        {
            problems.Add(new($"The support dates are from {time.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}, so newer ones are missing."));
        }

        if (work.Comparison.Result?.Calendar.Unused is { Count: > 0 } unused)
        {
            problems.Add(new($"These products of your own support dates are never found, because nothing identifies them: {string.Join(", ", unused)}."));
        }

        return problems;
    }

    private List<(string Platform, Problem Problem)> CreatePlatformProblems(Work work, InstanceLimits limits) => GetReading(work) is not { } reading ? [] :
    [
        .. reading.PlatformProblems,
        .. reading.Platforms
            .Where(x => (clock.GetUtcNow() - x.ConfirmedAt > limits.SupportDataAge) && !reading.PlatformProblems.Any(p => (p.Platform == x.Id) && !p.Problem.IsLeftOut))
            .Select(x => (x.Id, new Problem($"The entries of {x.Name} are from {x.ConfirmedAt!.Value.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}, so newer ones are missing."))),
    ];

    // A new SBOM has other components
    private static (Guid Build, DateTimeOffset? Import) GetKey(HubProject project) => (project.Uuid, project.LastImport);

    private sealed class Work(Snapshot snapshot, Task<Comparison?> comparison)
    {
        private volatile bool _isStopped;
        private volatile Counts? _counts;

        public Snapshot Snapshot => snapshot;

        public Task<Comparison?> Comparison => comparison;

        /// <summary>A bundle has no content of its own.</summary>
        public IReadOnlyList<HubProject> Builds { get; } = [.. snapshot.Projects.Where(x => !x.IsBundle && Snapshot.HasSbom(x) && (x.IsActive || snapshot.IsInUse(x)))];

        public Task? Reading { get; set; }

        public DateTimeOffset EndedAt { get; set; }

        public ConcurrentDictionary<Guid, string> Failures { get; } = [];

        public bool IsStopped => _isStopped;

        public void Stop() => _isStopped = true;

        /// <summary>Millions of names, so only when there is another build. The builds of one reading only get more.</summary>
        public (IReadOnlyDictionary<FindingUse, int> NotCovered, IReadOnlyDictionary<FindingUse, int> FromDistribution) Count(Dictionary<Guid, BuildMatches> builds)
        {
            var counts = _counts;
            if (counts?.Builds != builds.Count)
            {
                _counts = counts = new Counts(builds.Count, SupportViews.CountComponents(snapshot, builds, x => x.NotCovered), SupportViews.CountComponents(snapshot, builds, x => x.FromDistribution));
            }

            return (counts.NotCovered, counts.FromDistribution);
        }

        private sealed record Counts(int Builds, IReadOnlyDictionary<FindingUse, int> NotCovered, IReadOnlyDictionary<FindingUse, int> FromDistribution);
    }

    private sealed record Comparison(string Stamp, SupportCalendar Calendar)
    {
        private readonly ConcurrentDictionary<string, string> _names = new(StringComparer.Ordinal);

        public ConcurrentDictionary<(Guid Build, DateTimeOffset? Import), BuildMatches> Builds { get; } = [];

        // The same library is in most builds, and would otherwise be in the memory thousands of times
        public IReadOnlyList<string> Share(IReadOnlyList<string> names) => [.. names.Select(x => _names.GetOrAdd(x, x))];
    }
}
