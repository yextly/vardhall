using System.Collections.Concurrent;
using System.Globalization;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Kubernetes;
using Yextly.Vardhall.Hub.Commands;
using Yextly.Vardhall.Hub.Expiry;
using Yextly.Vardhall.Hub.FalseAlarms;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;
using V1 = Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>Reads the plugins, and keeps the result for a short time. Requests at the same time wait for the same reading.</summary>
internal sealed class HubReader : IDisposable
{
    private const string BadPlatformId = "The id of a platform can have only small letters, digits, points and hyphens, and starts with a letter or a digit.";

    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>A reading with a problem is not kept long, because many pass by themselves.</summary>
    public static readonly TimeSpan IncompleteLifetime = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan _statusWait = TimeSpan.FromSeconds(2);

    private readonly PluginSettings _settings;
    private readonly TimeProvider _clock;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly IPlaceStore _places;
    private readonly IExpiryStore _expiry;
    private readonly IVmStore _vms;
    private readonly IEarlierEnvironments _earlier;
    private readonly LinkState _linkState;
    private readonly IContainerContents _contents;
    private readonly LimitCache _limits;
    private readonly List<PluginContainer> _containers;
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _fileSearch = new(1);
    private readonly SemaphoreSlim _componentSearch = new(1);
    private (string Version, Task<Reading> Reading)? _current;

    private volatile IReadOnlyList<Source> _sources = [];
    private volatile Task _support = Task.CompletedTask;

    public HubReader(PluginSettings settings, TimeProvider clock, AnswerCache cache, IPlaceStore places, IExpiryStore expiry, IVmStore vms, IEarlierEnvironments earlier, LinkState linkState, IContainerContents contents, LimitCache limits, ILogger<PluginContainer> logger, IHostApplicationLifetime lifetime)
    {
        _settings = settings;
        _clock = clock;
        _places = places;
        _expiry = expiry;
        _vms = vms;
        _earlier = earlier;
        _linkState = linkState;
        _contents = contents;
        _limits = limits;
        _lifetime = lifetime;
        _containers = [.. settings.Addresses.Select((x, i) => new PluginContainer(x, settings.Key, i + 1, cache, logger))];
    }

    /// <exception cref="PluginFailureException">The builds were never read, so nothing can be said.</exception>
    public async Task<Snapshot> GetAsync(CancellationToken cancellationToken)
    {
        var limits = await _limits.GetAsync(cancellationToken).ConfigureAwait(false);
        Task<Reading> current;
        lock (_lock)
        {
            if ((_current is not { } last) || (last.Version != limits.Version) || (last.Reading.IsCompleted && !IsFresh(last.Reading)))
            {
                // Not stopped with the request that started it, because others can wait for it
                _current = last = (limits.Version, Task.Run(() => ReadAsync(limits, _lifetime.ApplicationStopping), CancellationToken.None));
            }

            current = last.Reading;
        }

        return (await current.WaitAsync(cancellationToken).ConfigureAwait(false)).Snapshot;
    }

    /// <summary>How the plugins are, also when they gave nothing that a page can show.</summary>
    public async Task<IReadOnlyList<PluginStatus>> GetPluginsAsync(CancellationToken cancellationToken)
    {
        await TryGetAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _support.WaitAsync(_statusWait, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The list says it. This is the page that shows which source is slow
        }

        return [.. _sources.Select(x => x.CreateStatus())];
    }

    /// <summary>The platforms with a plugin, also when it does not answer.</summary>
    /// <returns>With a problem when a plugin never said what it is, because it could be one of them, and when one is left out.</returns>
    public async Task<(IReadOnlyList<PlatformLink> Platforms, IReadOnlyList<Problem> Problems)> GetPlatformsAsync(CancellationToken cancellationToken)
    {
        await TryGetAsync(cancellationToken).ConfigureAwait(false);
        var sources = _sources;
        return ([.. sources.Where(x => x.HasPlatform).Select(x => new PlatformLink(x.Plugin!.Id, x.Plugin.Name))],
        [
            .. (sources.Count == 0) || sources.Any(x => x.Plugin == null) ? new[] { new Problem("A plugin has not answered yet, so a platform can be missing.") } : [],
            // The first one with the id can be no platform at all
            .. sources.Any(x => x.IsLeftOut(V1.PluginKind.Platform)) ? new[] { new Problem("A platform can be missing, because of a mistake in the settings of the plugins.") } : [],
        ]);
    }

    private async Task TryGetAsync(CancellationToken cancellationToken)
    {
        try
        {
            await GetAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PluginFailureException)
        {
            // What the plugins are is known without the builds too
        }
    }

    public async Task<IReadOnlyList<BuildComponent>> GetComponentsAsync(Snapshot snapshot, HubProject project, CancellationToken cancellationToken)
    {
        if (snapshot.Inventory.Components.TryGetValue(project.Uuid, out var known))
        {
            return known;
        }

        return snapshot.Inventory.Components.GetOrAdd(project.Uuid, await ReadComponentsAsync(snapshot, project, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Does not keep them in the memory, for who reads the components of all the builds.</summary>
    public async Task<IReadOnlyList<BuildComponent>> ReadComponentsAsync(Snapshot snapshot, HubProject project, CancellationToken cancellationToken)
    {
        if (snapshot.Inventory.Components.TryGetValue(project.Uuid, out var known))
        {
            return known;
        }

        var source = FindInventory();
        return await source.Container.ReadComponentsAsync(source.Plugin!, project, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>How long a search waits for the one before. A browser gives up after 100 seconds, and the search itself takes time too. A test makes it shorter.</summary>
    public TimeSpan LongestSearchWait { get; set; } = TimeSpan.FromSeconds(20);

    /// <returns>No items when there are more than the limit.</returns>
    /// <exception cref="SearchBusyException">Another one takes too long.</exception>
    public async Task<(IReadOnlyList<(ComponentName Component, Guid Build)> Items, int Total)> FindComponentsAsync(string text, int limit, CancellationToken cancellationToken)
    {
        // One can read thousands of entries. Whoever leaves the page makes room for the next one
        if (!await _componentSearch.WaitAsync(LongestSearchWait, cancellationToken).ConfigureAwait(false))
        {
            throw new SearchBusyException();
        }

        try
        {
            var source = FindInventory();
            return await source.Container.FindComponentsAsync(source.Plugin!, text, limit, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _componentSearch.Release();
        }
    }

    /// <summary>The files that contain a component, for a page that is complete without them.</summary>
    /// <param name="snapshot">Keeps the result.</param>
    /// <param name="purl">Without qualifiers, and with the version.</param>
    /// <param name="limit">The highest number of builds with it.</param>
    /// <param name="cancellationToken">Stops only the waiting, so the next page has the result.</param>
    /// <returns>Null when they are not known, or more builds than the limit have it.</returns>
    public Task<IReadOnlyList<(Guid Build, string Path)>?> FindFilesAsync(Snapshot snapshot, string purl, int limit, CancellationToken cancellationToken) =>
        snapshot.Inventory.Files
            .GetOrAdd(purl, x => new(() => Task.Run(() => SearchFilesAsync(snapshot.Inventory, x, limit, _lifetime.ApplicationStopping), CancellationToken.None)))
            .Value.WaitAsync(cancellationToken);

    private async Task<IReadOnlyList<(Guid Build, string Path)>?> SearchFilesAsync(InventoryAnswer inventory, string purl, int limit, CancellationToken cancellationToken)
    {
        // Each one reads several builds at the same time. More would slow down the inventory for everybody else
        await _fileSearch.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var source = FindInventory();
            var (items, total) = await source.Container.FindFilesAsync(source.Plugin!, purl, limit, cancellationToken).ConfigureAwait(false);
            return total > limit ? null : items;
        }
        catch (PluginFailureException)
        {
            // Whoever asked the plugin wrote it to the log. The next page tries again
            inventory.Files.TryRemove(purl, out _);
            return null;
        }
        finally
        {
            _fileSearch.Release();
        }
    }

    /// <summary>Asks every plugin that looks for vulnerabilities.</summary>
    /// <exception cref="PluginFailureException">None of them answered.</exception>
    public async Task<(IReadOnlyList<string> Names, IReadOnlyList<Guid> Builds, IReadOnlyList<Problem> Problems)> FindVulnerabilityAsync(string number, CancellationToken cancellationToken)
    {
        var sources = _sources.Where(x => x.IsUsed && x.HasFindings).ToList();
        var answers = await Task.WhenAll(sources.Select(x => TryAsync(() => x.Container.FindVulnerabilityAsync(x.Plugin!, number, cancellationToken)))).ConfigureAwait(false);
        var problems = answers.Select(x => x.Failure).OfType<string>().ToList();

        return problems.Count == answers.Length
            ? throw new PluginFailureException(problems.FirstOrDefault() ?? "No plugin looks for vulnerabilities.")
            : ([.. answers.SelectMany(x => x.Content.Names ?? []).Distinct(StringComparer.OrdinalIgnoreCase)],
                [.. answers.SelectMany(x => x.Content.Builds ?? []).Distinct()],
                [.. problems.Select(x => new Problem("One of the sources of vulnerabilities did not answer, so more builds can be affected than this page shows.", x))]);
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
                ?? throw new PluginFailureException(silent?.Failure ?? sources.Find(x => x.HasBuilds)?.Failure ?? FindLeftOutInventory(sources) ?? "No plugin knows which builds there are.", canPassByItself: silent != null);
        }

        return new InventorySource { Container = source.Container, Plugin = source.Plugin! };
    }

    /// <summary>The builds as they are now, and what runs without an SBOM. Nothing about their content.</summary>
    /// <exception cref="PluginFailureException">The builds could not be read.</exception>
    public async Task<Snapshot> ReadCurrentBuildsAsync(CancellationToken cancellationToken)
    {
        var source = await GetInventoryAsync(cancellationToken).ConfigureAwait(false);
        var inventory = await source.Container.ReadCurrentBuildsAsync(source.Plugin, cancellationToken).ConfigureAwait(false);
        var contents = await _contents.GetAsync(cancellationToken).ConfigureAwait(false);
        var limits = await _limits.GetAsync(cancellationToken).ConfigureAwait(false);
        var places = await _places.GetAsync(cancellationToken).ConfigureAwait(false) ?? ReadTags(inventory, contents, await _earlier.GetAsync(cancellationToken).ConfigureAwait(false), limits);
        var expiry = await _expiry.GetAsync(cancellationToken).ConfigureAwait(false);
        var now = _clock.GetUtcNow();
        return new Snapshot(now, inventory, [], isComplete: false, [.. DescribeLinkFailures()], places, contents, limits: limits).AddExpiry(expiry, now);
    }

    public void Dispose()
    {
        _containers.ForEach(x => x.Dispose());
        _fileSearch.Dispose();
        _componentSearch.Dispose();
    }

    // An earlier container that never answered can be the one with the builds, and then this is another inventory
    private static Source? FindFirstInventory(IReadOnlyList<Source> sources) =>
        sources.TakeWhile(x => x.Plugin != null).FirstOrDefault(x => x.IsUsed && x.HasBuilds);

    private static string? FindLeftOutInventory(List<Source> sources) => sources.Find(x => x.IsLeftOut(V1.PluginKind.Inventory)) is { } source ? $"{source.Plugin!.Name} is not used. {source.Refusal}" : null;

    private Source FindInventory() => _sources.FirstOrDefault(x => x.IsUsed && x.HasBuilds) ?? throw new PluginFailureException("No plugin knows which builds there are.");

    private bool IsFresh(Task<Reading> reading) =>
        reading.IsCompletedSuccessfully && (_clock.GetUtcNow() - reading.Result.EndedAt < (reading.Result.Snapshot.Problems.Count == 0 ? Lifetime : IncompleteLifetime));

    // Also when the answer says that it is valid for longer. A source that works can say that, but nobody knows what one that is silent would say now
    private bool IsTooOld(Source source, InstanceLimits limits) => ((source.Failure ?? source.FindingsFailure ?? source.BuildsFailure) != null) && (_clock.GetUtcNow() - source.Findings!.ReadAt > limits.RuleSourceAge);

    private async Task<Reading> ReadAsync(InstanceLimits limits, CancellationToken cancellationToken)
    {
        var sources = await DescribeAsync(cancellationToken).ConfigureAwait(false);
        var inventories = Task.WhenAll(sources.Where(x => x.HasBuilds).Select(x => ReadAsync(x, x.Container.ReadBuildsAsync(x.Plugin!, x.Failure, cancellationToken))));
        var findings = Task.WhenAll(sources.Where(x => x.HasFindings).Select(x => ReadAsync(x, x.Container.ReadFindingsAsync(x.Plugin!, x.Failure, cancellationToken))));
        var support = ReadSupportAsync([.. sources.Where(x => x.HasSupport || x.HasPlatform || x.IsDuplicate)], cancellationToken);
        var fixes = ReadFixesAsync([.. sources.Where(x => x.HasFixes || x.IsDuplicate)], limits.FixesAge, cancellationToken);
        await Task.WhenAll(inventories, findings).ConfigureAwait(false);

        foreach (var (source, answer, failure, note) in await inventories.ConfigureAwait(false))
        {
            (source.Builds, source.BuildsFailure) = (answer, failure);
            source.Notes[PluginContent.Builds] = note;
        }

        foreach (var (source, answer, failure, note) in await findings.ConfigureAwait(false))
        {
            (source.Findings, source.FindingsFailure) = (answer, failure);
            source.Notes[PluginContent.Findings] = note;
        }

        lock (_lock)
        {
            // One with older limits can end later than the next one. It is still better than none
            if ((_current?.Version == limits.Version) || (_sources.Count == 0))
            {
                (_sources, _support) = (sources, Task.WhenAll(support, fixes));
            }
        }

        var inventory = sources.Find(x => x.HasBuilds);
        if (inventory?.Builds is not { } builds)
        {
            throw new PluginFailureException(inventory?.BuildsFailure ?? sources.Find(x => x.Plugin == null)?.Failure ?? FindLeftOutInventory(sources) ?? "No plugin knows which builds there are.");
        }

        var imports = builds.Content.Projects.ToDictionary(x => x.Uuid, x => x.LastImport);
        var answers = sources.Where(x => x.Findings != null).Select(x => x.Findings!.Content.WithoutNewer(imports, x.Findings.ReadAt) with { Plugin = x.Plugin!.Name, IsTooOld = IsTooOld(x, limits) }).ToList();
        // A container that never answered can hold anything. A second plugin with the same id would have vulnerabilities that nobody asks for
        var isComplete = sources.TrueForAll(x => (x.Plugin != null) && (!x.HasFindings || (x.Findings != null)) && !x.IsLeftOut(V1.PluginKind.CveFindings));
        var problems = sources.SelectMany(x => x.CreateProblems(sources.Count(s => s.HasFindings) == 1)).ToList();
        if (sources.TrueForAll(x => (x.Plugin != null) && !x.HasFindings && !x.IsLeftOut(V1.PluginKind.CveFindings)))
        {
            problems.Add(new("The vulnerabilities are not known, because nothing looks for them.", "None of the plugins gives vulnerabilities."));
        }

        // It would otherwise disappear without a word
        var known = builds.Content.Projects.Select(x => x.Uuid).ToHashSet();
        var other = answers.SelectMany(x => x.Findings).Select(x => x.Project).Where(x => !known.Contains(x)).Distinct().Count();
        if (other > 0)
        {
            problems.Add(new($"The vulnerabilities of {Text.Count(other, "build")} are missing here until the next reading, because the list of builds changed meanwhile."));
        }

        problems.AddRange(DescribeLinkFailures());
        var contents = await ReadContentsAsync(problems, cancellationToken).ConfigureAwait(false);
        var places = await ReadPlacesAsync(builds, contents, limits, problems, cancellationToken).ConfigureAwait(false);
        var expiry = await ReadExpiryAsync(problems, cancellationToken).ConfigureAwait(false);
        var vms = await ReadVmsAsync(problems, cancellationToken).ConfigureAwait(false);
        var now = _clock.GetUtcNow();
        return new Reading(new Snapshot(builds.ReadAt, builds.Content, answers, isComplete, problems, places, contents, support, fixes, limits).AddExpiry(expiry, now).AddVms(vms), now);
    }

    private IEnumerable<Problem> DescribeLinkFailures() => _linkState.Failures is { Count: > 0 } failures
        ? [new Problem("Dependency-Track could not be told about all the builds that are in use, so it may not look for new vulnerabilities in some of them. Vardhall tries it again every hour.", $"{failures[0]}{(failures.Count > 1 ? $" And {Text.Count(failures.Count - 1, "more failure")}." : "")}")]
        : [];

    private async Task<IReadOnlyList<Place>> ReadPlacesAsync(Dated<InventoryAnswer> builds, IReadOnlyList<ContainerContent> contents, InstanceLimits limits, List<Problem> problems, CancellationToken cancellationToken)
    {
        try
        {
            if (await _places.GetAsync(cancellationToken).ConfigureAwait(false) is { } places)
            {
                return places;
            }

            var (running, files) = await _earlier.GetAsync(cancellationToken).ConfigureAwait(false);
            // Builds from an older answer do not have what a later file says
            return ReadTags(builds.Content, contents, (running, files.Where(x => x.Value.SavedAt <= builds.ReadAt).ToDictionary(StringComparer.OrdinalIgnoreCase)), limits);
        }
        catch (Exception ex) when (SignInSetup.IsFromDatabase(ex))
        {
            // The tags say the same, apart from what has no SBOM and what changed in the last minutes
            problems.Add(new("What the environments run is from the tags in Dependency-Track, so builds without an SBOM and the last changes can be missing here.", "The database of Vardhall did not answer."));
            return ReadTags(builds.Content, contents, ([], new Dictionary<string, FileAge>()), limits);
        }
    }

    private IReadOnlyList<Place> ReadTags(InventoryAnswer inventory, IReadOnlyList<ContainerContent> contents, (IReadOnlyList<UncheckedContainer> Running, IReadOnlyDictionary<string, FileAge> Files) earlier, InstanceLimits limits)
    {
        var current = ContainerContent.FindCurrent(contents, inventory.Projects, inventory.Bundles, earlier.Running.Select(x => x.Container));
        return TagReader.Read(inventory.Projects, new BundleLinks(inventory.Projects, inventory.Bundles, current), earlier.Running, earlier.Files, limits.Expiry, _clock.GetUtcNow());
    }

    private async Task<ExpiryRecord?> ReadExpiryAsync(List<Problem> problems, CancellationToken cancellationToken)
    {
        try
        {
            return await _expiry.GetAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (SignInSetup.IsFromDatabase(ex))
        {
            problems.Add(new("What ends soon could not be read, so nothing here says it.", "The database of Vardhall did not answer."));
            return null;
        }
    }

    private async Task<IReadOnlyList<StoredVm>> ReadVmsAsync(List<Problem> problems, CancellationToken cancellationToken)
    {
        try
        {
            return await _vms.GetAllAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (SignInSetup.IsFromDatabase(ex))
        {
            problems.Add(new("When the SBOMs of the VMs were made could not be read, so an old one can look newer here.", "The database of Vardhall did not answer."));
            return [];
        }
    }

    private async Task<IReadOnlyList<ContainerContent>> ReadContentsAsync(List<Problem> problems, CancellationToken cancellationToken)
    {
        try
        {
            return await _contents.GetAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (SignInSetup.IsFromDatabase(ex))
        {
            problems.Add(new("Which applications the containers say they have inside could not be read, so it can be missing here where some of them are in use.", "The database of Vardhall did not answer."));
            return [];
        }
    }

    private static async Task<SupportReading> ReadSupportAsync(IReadOnlyList<Source> sources, CancellationToken cancellationToken)
    {
        var dates = Task.WhenAll(sources.Where(x => x.HasSupport).Select(x => ReadAsync(x, x.Container.ReadSupportAsync(x.Plugin!, x.Failure, cancellationToken))));
        var platforms = Task.WhenAll(sources.Where(x => x.HasPlatform).Select(x => ReadAsync(x, x.Container.ReadPlatformAsync(x.Plugin!, x.Failure, cancellationToken))));
        await Task.WhenAll(dates, platforms).ConfigureAwait(false);
        foreach (var (source, answer, failure, note) in await dates.ConfigureAwait(false))
        {
            (source.Support, source.SupportFailure) = (answer, failure);
            source.Notes[PluginContent.SupportDates] = note;
        }

        foreach (var (source, answer, failure, note) in await platforms.ConfigureAwait(false))
        {
            // The parts of one would be counted for the other
            if (answer != null && FindOverlap(sources, source.Plugin!.Id, answer.Content.Prefix) is { } other)
            {
                (source.Platform, source.PlatformFailure) = (null, $"Its parts cannot be told from those of {other}.");
                source.Notes[PluginContent.Retirements] = new SourceNote(source.PlatformFailure, [], IsAnswerMissing: false, IsRefused: true);
                continue;
            }

            (source.Platform, source.PlatformFailure) = (answer, failure);
            source.Notes[PluginContent.Retirements] = note;
        }

        return new SupportReading(
            [.. sources.Where(x => x.Support != null).Select(x => x.Support!.Content.From(x.Plugin!.Name))],
            [.. sources.Select(x => x.Platform is { } platform ? platform.Content with { ConfirmedAt = platform.ReadAt } : null).OfType<Platform>()],
            sources.Min(x => x.Support?.ReadAt),
            [.. sources.SelectMany(x => x.CreateSupportProblems(sources.Count(s => s.HasSupport) == 1))],
            [.. sources.SelectMany(x => x.CreatePlatformProblems().Select(p => (x.Plugin!.Id, p)))]);
    }

    /// <returns>The name of the platform that the parts belong to already.</returns>
    private static string? FindOverlap(IReadOnlyList<Source> sources, string id, string prefix)
    {
        // Whatever the order of the plugins is
        if ((id != KubernetesRelease.Platform) && AreOverlapping(prefix, KubernetesApi.PurlPrefix))
        {
            return "Kubernetes";
        }

        return sources.FirstOrDefault(x => x.Platform is { } other && AreOverlapping(prefix, other.Content.Prefix))?.Plugin!.Name;
    }

    private static bool AreOverlapping(string first, string second) => first.StartsWith(second, StringComparison.OrdinalIgnoreCase) || second.StartsWith(first, StringComparison.OrdinalIgnoreCase);

    private async Task<FixesReading> ReadFixesAsync(IReadOnlyList<Source> sources, TimeSpan maximumAge, CancellationToken cancellationToken)
    {
        foreach (var (source, answer, failure, note) in await Task.WhenAll(sources.Where(x => x.HasFixes).Select(x => ReadAsync(x, x.Container.ReadFixesAsync(x.Plugin!, maximumAge, x.Failure, cancellationToken)))).ConfigureAwait(false))
        {
            source.AreFixesTooOld = (answer != null) && (_clock.GetUtcNow() - answer.ReadAt > maximumAge);
            (source.Fixes, source.FixesFailure) = (answer, source.AreFixesTooOld ? $"{failure} Its fixes are older than {Text.Count(maximumAge.Days, "day")}, so they are not used.".TrimStart() : failure);
            source.Notes[PluginContent.Fixes] = note with { Failure = source.FixesFailure, IsRefused = source.AreFixesTooOld };
        }

        var current = sources.Where(x => !x.AreFixesTooOld).Select(x => x.Fixes).OfType<Dated<FixesAnswer>>().ToList();
        return new FixesReading(new FixCatalog(current.SelectMany(x => x.Content.Fixes)), [.. sources.SelectMany(x => x.CreateFixesProblems())], current.Min(x => (DateTimeOffset?)x.ReadAt), maximumAge);
    }

    private async Task<List<Source>> DescribeAsync(CancellationToken cancellationToken)
    {
        var sources = (await Task.WhenAll(_containers.Select(x => DescribeAsync(x, cancellationToken))).ConfigureAwait(false)).SelectMany(x => x).ToList();
        Select(sources);
        return sources;
    }

    private static async Task<IEnumerable<Source>> DescribeAsync(PluginContainer container, CancellationToken cancellationToken)
    {
        var (plugins, failure, _) = await container.DescribeAsync(cancellationToken).ConfigureAwait(false);
        return plugins != null
            ? plugins.Content.Select(x => new Source(container, x) { Failure = failure })
            : [new Source(container, null) { Failure = failure }];
    }

    private static bool IsForAddress(string id) => char.IsAsciiLetterOrDigit(id[0]) && id.All(x => char.IsAsciiLetterLower(x) || char.IsAsciiDigit(x) || (x is '.' or '-'));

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
            source.HasSupport = plugin.Kinds.Contains(V1.PluginKind.Lifecycle);
            // The rest of what it gives has no page of its own, and must not disappear
            var isWithoutPage = plugin.Kinds.Contains(V1.PluginKind.Platform) && !IsForAddress(plugin.Id);
            source.HasPlatform = plugin.Kinds.Contains(V1.PluginKind.Platform) && !isWithoutPage;
            source.PlatformFailure = isWithoutPage ? BadPlatformId : null;
            source.HasFixes = plugin.Kinds.Contains(V1.PluginKind.Fixes);
            if (!source.HasFindings && !source.HasBuilds && !source.HasSupport && !source.HasPlatform && !source.HasFixes)
            {
                source.Refusal = isWithoutPage ? BadPlatformId : plugin.Kinds.Contains(V1.PluginKind.Inventory) ? "Another plugin already gives the builds." : "It has nothing that this version of Vardhall can use.";
            }
            else if (plugin.ContractVersion != PluginServer.ContractVersion)
            {
                // Its earlier answers are still true, and what it would say now is missing
                source.Failure = $"{plugin.Name} is not used, because it has version {plugin.ContractVersion} of the contract and Vardhall version {PluginServer.ContractVersion}.";
                source.IsOtherVersion = true;
            }
        }
    }

    private static async Task<(Source Source, Dated<T>? Answer, string? Failure, SourceNote Note)> ReadAsync<T>(Source source, Task<CachedAnswer<T>> read)
    {
        var (answer, failure, causes) = await read.ConfigureAwait(false);
        // What another version of the contract would say is missing, also while the earlier answer is valid
        return (source, answer, failure ?? (source.IsOtherVersion ? source.Failure : null), new SourceNote(failure, causes, (failure != null) && (causes.Count == 0)));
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

    /// <param name="Failure">Why the answer is not current, for people. Null when it is.</param>
    /// <param name="Causes">Why the plugin could not read its own sources.</param>
    /// <param name="IsAnswerMissing">The plugin gave no complete answer that makes sense, and no cause.</param>
    /// <param name="IsRefused">Vardhall itself decided not to use the answer.</param>
    private sealed record SourceNote(string? Failure, IReadOnlyList<PluginFailure> Causes, bool IsAnswerMissing, bool IsRefused = false);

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

        /// <summary>What the page of the plugins says about each answer. It is written at once, because the page can read it meanwhile.</summary>
        public ConcurrentDictionary<PluginContent, SourceNote> Notes { get; } = [];

        public bool HasBuilds { get; set; }

        public bool HasFindings { get; set; }

        public string? BuildsFailure { get; set; }

        public bool HasSupport { get; set; }

        public string? FindingsFailure { get; set; }

        public string? SupportFailure { get; set; }

        public bool HasPlatform { get; set; }

        public string? PlatformFailure { get; set; }

        public bool HasFixes { get; set; }

        public string? FixesFailure { get; set; }

        public bool AreFixesTooOld { get; set; }

        public Dated<FixesAnswer>? Fixes { get; set; }

        public Dated<InventoryAnswer>? Builds { get; set; }

        public Dated<FindingsAnswer>? Findings { get; set; }

        public Dated<SupportAnswer>? Support { get; set; }

        public Dated<Platform>? Platform { get; set; }

        public bool IsUsed => (plugin != null) && (Refusal == null) && !IsOtherVersion;

        /// <summary>Nobody decided to do without it, unlike a plugin that is not allowed to give names to a service outside.</summary>
        public bool IsLeftOut(V1.PluginKind kind) => IsDuplicate && plugin!.Kinds.Contains(kind);

        /// <param name="isOnlyScanner">No other plugin gives vulnerabilities, so without this one there are none.</param>
        public IEnumerable<Problem> CreateProblems(bool isOnlyScanner)
        {
            if (plugin == null)
            {
                return [new("One of the sources of these pages did not answer, so something can be missing here.", Failure)];
            }

            if (IsLeftOut(V1.PluginKind.CveFindings))
            {
                return [DescribeLeftOut("vulnerabilities")];
            }

            var failures = new[] { (Content: "builds", Reason: BuildsFailure, Builds?.ReadAt), (Content: isOnlyScanner ? "vulnerabilities" : "vulnerabilities of one source", Reason: FindingsFailure, Findings?.ReadAt) }.Where(x => x.Reason != null);
            return failures
                .GroupBy(x => (x.Reason, IsKept: x.ReadAt != null))
                .Select(x => (Contents: string.Join(" and ", x.Select(f => f.Content)), x.Key.Reason, ReadAt: x.Min(f => f.ReadAt)))
                .Select(x => Describe(x.Contents, x.Reason!, x.ReadAt))
                .Concat((Findings?.Content.Problems ?? []).Select(x => new Problem("A part of the vulnerabilities, or of what could not be checked, is missing or old.", Name(x))));
        }

        /// <summary>Only for the pages that show support dates.</summary>
        /// <param name="isOnlySource">No other plugin gives support dates. With several, a page can show the content of one below the failure of another.</param>
        public IEnumerable<Problem> CreateSupportProblems(bool isOnlySource) =>
        [
            .. IsLeftOut(V1.PluginKind.Lifecycle) ? new[] { DescribeLeftOut("support dates") } : [],
            .. SupportFailure != null ? new[] { Describe(isOnlySource ? "support dates" : "support dates of one source", SupportFailure, Support?.ReadAt) } : [],
            .. (Support?.Content.Problems ?? []).Select(x => new Problem("A part of the support dates is missing or old.", Name(x))),
        ];

        /// <summary>Only for the page of the platform, and for the one of a build.</summary>
        public IEnumerable<Problem> CreatePlatformProblems() =>
        [
            .. IsLeftOut(V1.PluginKind.Platform) ? new[] { DescribeLeftOut("entries") } : [],
            .. PlatformFailure != null ? new[] { Describe($"entries of {plugin!.Name}", PlatformFailure, Platform?.ReadAt) } : [],
            .. (Platform?.Content.Problems ?? []).Select(x => new Problem($"A part of the entries of {plugin!.Name} is missing or old.", Name(x))),
        ];

        /// <summary>An answer of the last days is no problem for the reader, because what was fixed mostly stays fixed. The page of the plugins says it.</summary>
        public IEnumerable<Problem> CreateFixesProblems() => IsLeftOut(V1.PluginKind.Fixes)
            ? [new Problem("A part of the false alarms is not recognized, so they are in the lists.", Name(Refusal!))]
            : (FixesFailure != null) && ((Fixes == null) || AreFixesTooOld)
            ? [new Problem("A part of the false alarms is not recognized, so they are in the lists.", Name(FixesFailure))]
            : [];

        private Problem DescribeLeftOut(string contents) => new($"The {contents} of one source are missing here, because of a mistake in the settings.", Name(Refusal!), IsLeftOut: true);

        private Problem Describe(string contents, string reason, DateTimeOffset? readAt) => new(
            readAt is { } time
                ? $"The {contents} are from {time.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC, because newer ones could not be read."
                : $"The {contents} are not known, because they could not be read.",
            Name(reason));

        private string Name(string reason) => reason.Contains(plugin!.Name, StringComparison.Ordinal) ? reason : $"{plugin.Name}: {reason}";

        private static IEnumerable<string> DescribeNotLoaded(List<PluginFailure> causes) =>
            causes.Where(x => x.Kind == PluginFailureKind.NotLoaded).Select(x => x.Source).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } sources
                ? [$"{string.Join(" and ", sources)} could not be loaded the last time, so a part of its data can be old or missing."]
                : [];

        public PluginStatus CreateStatus()
        {
            // A copy, because others can write meanwhile
            var copy = Notes.ToArray().ToDictionary();
            List<SourceNote> notes = [.. copy.OrderBy(x => x.Key).Select(x => x.Value)];
            // Known before anything is asked
            var badPlatform = HasPlatform ? null : PlatformFailure;
            var reasons = new[] { Refusal, Failure, badPlatform }.Concat(notes.Select(x => x.Failure)).OfType<string>().Distinct().ToList();
            // A kept answer can have a cause from before the container stopped, which says nothing about that
            // The answers for the builds and for the vulnerabilities fail for the same reason
            List<PluginFailure> causes = [.. notes.Where(_ => Failure == null).SelectMany(x => x.Causes).GroupBy(x => (x.Source, x.Kind, x.HttpStatus)).Select(x => x.MaxBy(f => f.AttemptedAt)!)];

            return new PluginStatus
            {
                Name = plugin?.Name ?? container.Label,
                Contents = [.. HasBuilds ? new[] { PluginContent.Builds } : [], .. HasFindings ? new[] { PluginContent.Findings } : [], .. HasSupport ? new[] { PluginContent.SupportDates } : [], .. HasPlatform ? new[] { PluginContent.Retirements } : [], .. HasFixes ? new[] { PluginContent.Fixes } : []],
                State = (Refusal != null) || IsOtherVersion ? PluginState.NotUsed : reasons.Count > 0 ? PluginState.Failed : causes.Count > 0 ? PluginState.OldData : PluginState.Working,
                Container = container.Label,
                Id = plugin?.Id,
                Failures = causes,
                IsAnswerMissing = (Failure != null) || notes.Exists(x => x.IsAnswerMissing),
                IsAnswerRefused = (badPlatform != null) || notes.Exists(x => x.IsRefused),
                Reason = reasons.Count > 0 ? string.Join(' ', reasons)
                    : HasSupport && !copy.ContainsKey(PluginContent.SupportDates) ? "Its support dates are still being read."
                    : HasPlatform && !copy.ContainsKey(PluginContent.Retirements) ? "Its entries are still being read."
                    : HasFixes && !copy.ContainsKey(PluginContent.Fixes) ? "Its fixes are still being read."
                    : (Findings?.Content.Problems ?? []).Concat(Support?.Content.Problems ?? []).Concat(Platform?.Content.Problems ?? []).Concat(Fixes?.Content.Problems ?? []).Concat(DescribeNotLoaded(causes)).ToList() is { Count: > 0 } problems ? string.Join(' ', problems)
                    : causes.Count > 0 ? "It could not read a source of its own the last time." : null,
                // The oldest one, because a page can need all of them
                AnsweredAt = new[] { Builds?.ReadAt, Findings?.ReadAt, Support?.ReadAt, Platform?.ReadAt, Fixes?.ReadAt }.Min(),
            };
        }
    }
}
