using System.Globalization;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Web.Client.Contracts;
using V1 = Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>Reads the plugins, and keeps the result for a short time. Requests at the same time wait for the same reading.</summary>
internal sealed class HubReader : IDisposable
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>A reading with a problem is not kept long, because many pass by themselves.</summary>
    public static readonly TimeSpan IncompleteLifetime = TimeSpan.FromSeconds(30);

    private readonly PluginSettings _settings;
    private readonly TimeProvider _clock;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly List<PluginContainer> _containers;
    private readonly Lock _lock = new();
    private Task<Reading>? _current;

    // The last complete answers. Only the reading that runs changes them, and there is never more than one
    private readonly Dictionary<PluginContainer, IReadOnlyList<V1.PluginDescription>> _descriptions = [];
    private readonly Dictionary<string, Dated<InventoryAnswer>> _inventories = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dated<FindingsAnswer>> _findings = new(StringComparer.Ordinal);
    private volatile IReadOnlyList<Source> _sources = [];

    public HubReader(PluginSettings settings, TimeProvider clock, ILogger<PluginContainer> logger, IHostApplicationLifetime lifetime)
    {
        _settings = settings;
        _clock = clock;
        _lifetime = lifetime;
        _containers = [.. settings.Addresses.Select((x, i) => new PluginContainer(x, settings.Key, i + 1, logger))];
    }

    /// <exception cref="PluginFailureException">The builds were never read, so nothing can be said.</exception>
    public async Task<Snapshot> GetAsync(CancellationToken cancellationToken)
    {
        Task<Reading> current;
        lock (_lock)
        {
            if ((_current == null) || (_current.IsCompleted && !IsFresh(_current)))
            {
                // Not stopped with the request that started it, because others can wait for it
                _current = Task.Run(() => ReadAsync(_lifetime.ApplicationStopping), CancellationToken.None);
            }

            current = _current;
        }

        return (await current.WaitAsync(cancellationToken).ConfigureAwait(false)).Snapshot;
    }

    /// <summary>How the plugins are, also when they gave nothing that a page can show.</summary>
    public async Task<IReadOnlyList<PluginStatus>> GetPluginsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await GetAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PluginFailureException)
        {
            // The list says it
        }

        return [.. _sources.Select(x => x.CreateStatus())];
    }

    public async Task<IReadOnlyList<BuildComponent>> GetComponentsAsync(Snapshot snapshot, HubProject project, CancellationToken cancellationToken)
    {
        if (snapshot.Inventory.Components.TryGetValue(project.Uuid, out var known))
        {
            return known;
        }

        var source = FindInventory();
        var components = await source.Container.ReadComponentsAsync(source.Plugin!, project.Uuid, cancellationToken).ConfigureAwait(false);
        return snapshot.Inventory.Components.GetOrAdd(project.Uuid, components);
    }

    /// <returns>No items when there are more than the limit.</returns>
    public Task<(IReadOnlyList<(ComponentName Component, Guid Build)> Items, int Total)> FindComponentsAsync(string text, int limit, CancellationToken cancellationToken)
    {
        var source = FindInventory();
        return source.Container.FindComponentsAsync(source.Plugin!, text, limit, cancellationToken);
    }

    /// <summary>Asks every plugin that looks for vulnerabilities.</summary>
    /// <exception cref="PluginFailureException">None of them answered.</exception>
    public async Task<(IReadOnlyList<string> Names, IReadOnlyList<Guid> Builds, IReadOnlyList<string> Problems)> FindVulnerabilityAsync(string number, CancellationToken cancellationToken)
    {
        var sources = _sources.Where(x => x.IsUsed && x.HasFindings).ToList();
        var answers = await Task.WhenAll(sources.Select(x => TryAsync(() => x.Container.FindVulnerabilityAsync(x.Plugin!, number, cancellationToken)))).ConfigureAwait(false);
        var problems = answers.Select(x => x.Failure).OfType<string>().ToList();

        return problems.Count == answers.Length
            ? throw new PluginFailureException(problems.FirstOrDefault() ?? "No plugin looks for vulnerabilities.")
            : ([.. answers.SelectMany(x => x.Content.Names ?? []).Distinct(StringComparer.OrdinalIgnoreCase)],
                [.. answers.SelectMany(x => x.Content.Builds ?? []).Distinct()],
                [.. problems.Select(x => $"{x} Its answer is missing here.")]);
    }

    /// <summary>Like <see cref="FindVulnerabilityAsync"/>, for an answer that has no place to say that a part is missing.</summary>
    /// <exception cref="PluginFailureException">One of the plugins did not answer.</exception>
    public async Task<(IReadOnlyList<string> Names, IReadOnlyList<Guid> Builds, IReadOnlyList<string> NotAsked)> FindVulnerabilityEverywhereAsync(string number, CancellationToken cancellationToken)
    {
        var sources = await DescribeAsync(cancellationToken).ConfigureAwait(false);
        // It can hold anything
        if (sources.Find(x => x.Plugin == null) is { } silent)
        {
            throw new PluginFailureException(silent.Failure!, canPassByItself: true);
        }

        // Nobody decided that, so it is a mistake in the settings
        if (sources.Find(x => x.IsDuplicate) is { } duplicate)
        {
            throw new PluginFailureException($"{duplicate.Plugin!.Name} is not used. {duplicate.Refusal}");
        }

        var searching = sources.Where(x => x.HasFindings).ToList();
        if (searching.Count == 0)
        {
            throw new PluginFailureException("No plugin looks for vulnerabilities.");
        }

        if (searching.Find(x => x.IsOtherVersion) is { } other)
        {
            throw new PluginFailureException(other.Failure!);
        }

        var answers = await Task.WhenAll(searching.Select(x => x.Container.FindVulnerabilityAsync(x.Plugin!, number, cancellationToken))).ConfigureAwait(false);
        return ([.. answers.SelectMany(x => x.Names).Distinct(StringComparer.OrdinalIgnoreCase)], [.. answers.SelectMany(x => x.Builds).Distinct()], [.. sources.Where(x => x.IsForbidden).Select(x => x.Plugin!.Name)]);
    }

    /// <summary>For the commands. They change the builds or need them as they are now, so they do not use what was read for the pages.</summary>
    /// <exception cref="PluginFailureException">No plugin knows the builds.</exception>
    public async Task<InventorySource> GetInventoryAsync(CancellationToken cancellationToken)
    {
        var source = FindFirstInventory(_sources);
        if (source == null)
        {
            var sources = await DescribeAsync(cancellationToken).ConfigureAwait(false);
            var silent = sources.Find(x => x.Plugin == null);
            source = FindFirstInventory(sources)
                ?? throw new PluginFailureException(silent?.Failure ?? sources.Find(x => x.HasBuilds)?.Failure ?? "No plugin knows which builds there are.", canPassByItself: silent != null);
        }

        return new InventorySource { Container = source.Container, Plugin = source.Plugin! };
    }

    public void Dispose() => _containers.ForEach(x => x.Dispose());

    // An earlier container that never answered can be the one with the builds, and then this is another inventory
    private static Source? FindFirstInventory(IReadOnlyList<Source> sources) =>
        sources.TakeWhile(x => x.Plugin != null).FirstOrDefault(x => x.IsUsed && x.HasBuilds);

    private Source FindInventory() => _sources.FirstOrDefault(x => x.IsUsed && x.HasBuilds) ?? throw new PluginFailureException("No plugin knows which builds there are.");

    private bool IsFresh(Task<Reading> reading) =>
        reading.IsCompletedSuccessfully && (_clock.GetUtcNow() - reading.Result.EndedAt < (reading.Result.Snapshot.Problems.Count == 0 ? Lifetime : IncompleteLifetime));

    private async Task<Reading> ReadAsync(CancellationToken cancellationToken)
    {
        var sources = await DescribeAsync(cancellationToken).ConfigureAwait(false);
        var inventories = Task.WhenAll(sources.Where(x => x.HasBuilds).Select(x => ReadAsync(x, () => x.Container.ReadBuildsAsync(x.Plugin!, cancellationToken))));
        var findings = Task.WhenAll(sources.Where(x => x.HasFindings).Select(x => ReadAsync(x, () => x.Container.ReadFindingsAsync(x.Plugin!, cancellationToken))));
        await Task.WhenAll(inventories, findings).ConfigureAwait(false);

        foreach (var (source, answer, failure) in await inventories.ConfigureAwait(false))
        {
            (source.Builds, source.BuildsFailure) = (Keep(_inventories, source, answer), failure);
        }

        foreach (var (source, answer, failure) in await findings.ConfigureAwait(false))
        {
            (source.Findings, source.FindingsFailure) = (Keep(_findings, source, answer), failure);
        }

        _sources = sources;
        var inventory = sources.Find(x => x.HasBuilds);
        if (inventory?.Builds is not { } builds)
        {
            throw new PluginFailureException(inventory?.BuildsFailure ?? sources.Find(x => x.Plugin == null)?.Failure ?? "No plugin knows which builds there are.");
        }

        var answers = sources.Select(x => x.Findings?.Content).OfType<FindingsAnswer>().ToList();
        // A container that never answered can hold anything
        var isComplete = sources.TrueForAll(x => (x.Plugin != null) && (!x.HasFindings || (x.Findings != null)));
        var problems = sources.SelectMany(x => x.CreateProblems()).ToList();
        if (sources.TrueForAll(x => (x.Plugin != null) && !x.HasFindings))
        {
            problems.Add("The findings are not known. No plugin looks for vulnerabilities.");
        }

        // It would otherwise disappear without a word
        var known = builds.Content.Projects.Select(x => x.Uuid).ToHashSet();
        var other = answers.SelectMany(x => x.Findings).Select(x => x.Project).Where(x => !known.Contains(x)).Distinct().Count();
        if (other > 0)
        {
            problems.Add($"The findings of {other} builds are missing here until the next reading, because the list of builds changed meanwhile.");
        }

        return new Reading(new Snapshot(builds.ReadAt, builds.Content, answers, isComplete, problems), _clock.GetUtcNow());
    }

    private async Task<List<Source>> DescribeAsync(CancellationToken cancellationToken)
    {
        var sources = (await Task.WhenAll(_containers.Select(x => DescribeAsync(x, cancellationToken))).ConfigureAwait(false)).SelectMany(x => x).ToList();
        Select(sources);
        return sources;
    }

    private async Task<IEnumerable<Source>> DescribeAsync(PluginContainer container, CancellationToken cancellationToken)
    {
        var (plugins, failure) = await TryAsync(() => container.DescribeAsync(cancellationToken)).ConfigureAwait(false);
        lock (_descriptions)
        {
            if (plugins != null)
            {
                _descriptions[container] = plugins;
            }

            return _descriptions.TryGetValue(container, out var known)
                ? [.. known.Select(x => new Source(container, x) { Failure = failure })]
                : [new Source(container, null) { Failure = failure }];
        }
    }

    // Decides what to use of what the plugins offer
    private void Select(IReadOnlyList<Source> sources)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var hasInventory = false;

        foreach (var source in sources)
        {
            if (source.Plugin is not { } plugin)
            {
                continue;
            }

            if (!ids.Add(plugin.Id))
            {
                source.Refusal = "Another plugin has the same id.";
                source.IsDuplicate = true;
                continue;
            }

            if (plugin.SendsNamesOutside && !_settings.AllowedOutside.Contains(plugin.Id))
            {
                source.Refusal = $"It gives the names of components to a service outside. To allow that, add {plugin.Id} to --{PluginSettings.AllowOption}.";
                source.IsForbidden = plugin.Kinds.Contains(V1.PluginKind.CveFindings);
                continue;
            }

            source.HasFindings = plugin.Kinds.Contains(V1.PluginKind.CveFindings);
            source.HasBuilds = plugin.Kinds.Contains(V1.PluginKind.Inventory) && !hasInventory;
            hasInventory |= source.HasBuilds;
            if (!source.HasFindings && !source.HasBuilds)
            {
                source.Refusal = plugin.Kinds.Contains(V1.PluginKind.Inventory) ? "Another plugin already gives the builds." : "It has nothing that this version of Vardhall can use.";
            }
            else if (plugin.ContractVersion != PluginServer.ContractVersion)
            {
                // Its earlier answers are still true, and what it would say now is missing
                source.Failure = $"{plugin.Name} is not used, because it has version {plugin.ContractVersion} of the contract and Vardhall version {PluginServer.ContractVersion}.";
                source.IsOtherVersion = true;
            }
        }
    }

    private async Task<(Source Source, Dated<T>? Answer, string? Failure)> ReadAsync<T>(Source source, Func<Task<T>> read)
        where T : class
    {
        var (content, failure) = source.Failure == null ? await TryAsync(read).ConfigureAwait(false) : (null, source.Failure);
        return (source, content == null ? null : new Dated<T>(content, _clock.GetUtcNow()), failure);
    }

    private static Dated<T>? Keep<T>(Dictionary<string, Dated<T>> kept, Source source, Dated<T>? answer)
    {
        if (answer != null)
        {
            kept[source.Plugin!.Id] = answer;
        }

        return kept.GetValueOrDefault(source.Plugin!.Id);
    }

    private static async Task<(T? Content, string? Failure)> TryAsync<T>(Func<Task<T>> read)
    {
        try
        {
            return (await read().ConfigureAwait(false), null);
        }
        catch (PluginFailureException ex)
        {
            return (default, ex.Message);
        }
    }

    private sealed record Reading(Snapshot Snapshot, DateTimeOffset EndedAt);

    /// <summary>One plugin in one reading. Without a description when its container never answered.</summary>
    private sealed class Source(PluginContainer container, V1.PluginDescription? plugin)
    {
        public PluginContainer Container => container;

        public V1.PluginDescription? Plugin => plugin;

        /// <summary>It has the id of another one.</summary>
        public bool IsDuplicate { get; set; }

        /// <summary>It looks for vulnerabilities, but nobody allowed it to give names to a service outside.</summary>
        public bool IsForbidden { get; set; }

        /// <summary>Why it gave nothing at all this time.</summary>
        public string? Failure { get; set; }

        /// <summary>Why nothing is asked.</summary>
        public string? Refusal { get; set; }

        public bool IsOtherVersion { get; set; }

        public bool HasBuilds { get; set; }

        public bool HasFindings { get; set; }

        public string? BuildsFailure { get; set; }

        public string? FindingsFailure { get; set; }

        public Dated<InventoryAnswer>? Builds { get; set; }

        public Dated<FindingsAnswer>? Findings { get; set; }

        public bool IsUsed => (plugin != null) && (Refusal == null) && !IsOtherVersion;

        public IEnumerable<string> CreateProblems()
        {
            if (plugin == null)
            {
                return [$"{Failure} What it knows is missing here."];
            }

            var failures = new[] { (Content: "builds", Reason: BuildsFailure, Builds?.ReadAt), (Content: "findings", Reason: FindingsFailure, Findings?.ReadAt) }.Where(x => x.Reason != null);
            return failures
                .GroupBy(x => (x.Reason, IsKept: x.ReadAt != null))
                .Select(x => (Contents: string.Join(" and ", x.Select(f => f.Content)), x.Key.Reason, ReadAt: x.Min(f => f.ReadAt)))
                .Select(x => x.ReadAt is { } time
                    ? $"{x.Reason} The {x.Contents} of {plugin.Name} are from {time.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC, so they are not current."
                    : $"The {x.Contents} of {plugin.Name} are not known. {x.Reason}")
                .Concat(FindingsFailure == null ? Findings?.Content.Problems ?? [] : []);
        }

        public PluginStatus CreateStatus()
        {
            var reasons = new[] { Refusal, Failure, BuildsFailure, FindingsFailure }.OfType<string>().Distinct().ToList();

            return new PluginStatus
            {
                Name = plugin?.Name ?? container.Label,
                Contents = [.. HasBuilds ? new[] { PluginContent.Builds } : [], .. HasFindings ? new[] { PluginContent.Findings } : []],
                State = (Refusal != null) || IsOtherVersion ? PluginState.NotUsed : reasons.Count > 0 ? PluginState.Failed : PluginState.Working,
                Reason = reasons.Count > 0 ? string.Join(' ', reasons) : Findings?.Content.Problems is { Count: > 0 } problems ? string.Join(' ', problems) : null,
                // The older one, because a page needs both
                AnsweredAt = Builds == null ? Findings?.ReadAt : Findings == null ? Builds.ReadAt : Builds.ReadAt < Findings.ReadAt ? Builds.ReadAt : Findings.ReadAt,
            };
        }
    }
}
