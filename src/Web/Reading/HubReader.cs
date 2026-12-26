using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Web.Reading;

/// <summary>Reads the hub, and keeps the result for a short time. Requests at the same time wait for the same reading.</summary>
internal sealed partial class HubReader(DependencyTrackClient client, IHub hub, TimeProvider clock, ILogger<HubReader> logger, IHostApplicationLifetime lifetime)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>A reading with a problem is not kept long, because many pass by themselves.</summary>
    public static readonly TimeSpan IncompleteLifetime = TimeSpan.FromSeconds(30);

    private readonly Lock _lock = new();
    private Task<Snapshot>? _current;

    public DependencyTrackClient Client => client;

    /// <exception cref="HubException">The builds could not be read, so nothing can be said.</exception>
    public Task<Snapshot> GetAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if ((_current == null) || (_current.IsCompleted && !IsFresh(_current)))
            {
                // Not stopped with the request that started it, because others can wait for it
                _current = Task.Run(() => ReadAsync(lifetime.ApplicationStopping), CancellationToken.None);
            }

            return _current.WaitAsync(cancellationToken);
        }
    }

    public async Task<IReadOnlyList<BuildComponent>> GetComponentsAsync(Snapshot snapshot, HubProject project, CancellationToken cancellationToken)
    {
        if (snapshot.Components.TryGetValue(project.Uuid, out var known))
        {
            return known;
        }

        var items = await client.GetListAsync($"/v1/component/project/{project.Uuid}", cancellationToken).ConfigureAwait(false);
        return snapshot.Components.GetOrAdd(project.Uuid, [.. items.Select(BuildComponent.Parse)]);
    }

    /// <summary>When the hub last looked for vulnerabilities in a build. Null when it never did.</summary>
    public async Task<DateTimeOffset?> GetAnalysisTimeAsync(HubProject project, CancellationToken cancellationToken)
    {
        var (body, _) = await client.SendAsync(HttpMethod.Get, $"/v1/project/{project.Uuid}", null, cancellationToken).ConfigureAwait(false);
        return (body?["lastVulnerabilityAnalysis"] as JsonValue)?.TryGetValue<long>(out var time) == true ? DateTimeOffset.FromUnixTimeMilliseconds(time) : null;
    }

    private bool IsFresh(Task<Snapshot> reading) =>
        reading.IsCompletedSuccessfully && (clock.GetUtcNow() - reading.Result.ReadAt < (reading.Result.Problems.Count == 0 ? Lifetime : IncompleteLifetime));

    private async Task<Snapshot> ReadAsync(CancellationToken cancellationToken)
    {
        var problems = new List<string>();

        var projects = await hub.GetProjectsAsync(cancellationToken).ConfigureAwait(false);
        var bundles = hub.GetBundlesAsync(projects, cancellationToken);
        var findings = TryReadAsync("The findings are not known.", "VIEW_VULNERABILITY", () => FindingReader.ReadFindingsAsync(client, cancellationToken));
        var uncheckedComponents = TryReadAsync("Which components could not be checked is not known.", "VIEW_POLICY_VIOLATION", () => FindingReader.ReadUncheckedAsync(client, cancellationToken));
        await Task.WhenAll(bundles, findings, uncheckedComponents).ConfigureAwait(false);

        problems.AddRange(new[] { (await findings.ConfigureAwait(false)).Problem, (await uncheckedComponents.ConfigureAwait(false)).Problem }.OfType<string>());

        // A build uploaded after the list of builds was read. It would otherwise disappear without a word
        var known = projects.Select(x => x.Uuid).ToHashSet();
        var all = (await findings.ConfigureAwait(false)).Items;
        if (all?.Where(x => !known.Contains(x.Project)).Select(x => x.Project).Distinct().Count() is int added and > 0)
        {
            problems.Add($"{added} builds were added while the hub was read. Their findings are missing here until the next reading.");
        }

        return new Snapshot(
            clock.GetUtcNow(),
            projects,
            await bundles.ConfigureAwait(false),
            all?.Where(x => known.Contains(x.Project)).ToList(),
            (await uncheckedComponents.ConfigureAwait(false)).Items,
            problems);
    }

    private async Task<(IReadOnlyList<T>? Items, string? Problem)> TryReadAsync<T>(string consequence, string permission, Func<Task<IReadOnlyList<T>>> read)
    {
        try
        {
            return (await read().ConfigureAwait(false), null);
        }
        catch (HubException ex)
        {
            LogProblem(DependencyTrackConnection.Redact(ex.Message));
            return (null, $"{consequence} {ex.Describe(permission)}");
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dependency-Track was not read completely. {Reason}")]
    private partial void LogProblem(string reason);
}
