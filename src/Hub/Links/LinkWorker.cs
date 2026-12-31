using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Commands;
using Yextly.Vardhall.Hub.Expiry;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.SignIn;

namespace Yextly.Vardhall.Hub.Links;

/// <summary>Tells Dependency-Track which builds are in use, and looks at what ends: at once after a change, and every hour, because Dependency-Track can refuse a build or be away. The commands never wait for it.</summary>
internal sealed partial class LinkWorker(HubReader reader, IPlaceStore store, IExpiryStore times, SbomReceiver uploads, ExpiryRound expiry, LinkState state, ILogger<LinkWorker> logger) : BackgroundService
{
    private static readonly TimeSpan _interval = TimeSpan.FromHours(1);

    // Not at once, because the plugins often start together with this
    private static readonly TimeSpan _firstWait = TimeSpan.FromMinutes(5);

    /// <summary>How long one end can go on when the hub stops. The host waits for 30 seconds, and the entry in the audit log needs some of it. Tests make it shorter.</summary>
    public TimeSpan LastWait { get; set; } = TimeSpan.FromSeconds(10);

    // One build that always fails must not keep the others waiting. After so many in a row, Dependency-Track is probably away, and each one can take minutes
    private const int MaximumFailuresInARow = 3;

    private readonly SemaphoreSlim _place = new(1);

    // Many calls arrive together, and one more round is enough for all of them
    private readonly Channel<bool> _signals = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    // Nobody knows whether Dependency-Track did these. The next round sees it
    private IReadOnlyList<LinkTarget> _maybeEnded = [];

    // When each build failed last, as a number that grows. The oldest failure is tried first, because a few that always fail would otherwise stop each round before the others have their turn
    private readonly Dictionary<Guid, long> _failures = [];
    private long _lastFailure;

    public void Signal() => _signals.Writer.TryWrite(true);

    /// <summary>One round. Another one at the same time waits for it.</summary>
    /// <exception cref="PluginFailureException">The builds could not be read.</exception>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        await _place.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await expiry.PrepareAsync(cancellationToken).ConfigureAwait(false);
            var snapshot = await reader.ReadCurrentBuildsAsync(cancellationToken).ConfigureAwait(false);
            await store.TakeOverAsync(snapshot.Usage.Places, snapshot.Projects.Count > 0, cancellationToken).ConfigureAwait(false);
            if (await store.NameDevicesAsync(snapshot.Usage.OldDevices, cancellationToken).ConfigureAwait(false))
            {
                // The times of the links are found by what they lead to
                snapshot = await reader.ReadCurrentBuildsAsync(cancellationToken).ConfigureAwait(false);
            }

            await expiry.RunAsync(snapshot, cancellationToken).ConfigureAwait(false);

            var changes = ActivityPlanner.FindChanges(snapshot);
            var source = await reader.GetInventoryAsync(cancellationToken).ConfigureAwait(false);
            var back = new List<LinkTarget>();
            List<LinkTarget> ended = [.. snapshot.Projects.Where(x => !x.IsActive).Select(ExpiryRecord.CreateTarget).Where(x => _maybeEnded.Contains(x))];
            _maybeEnded = [];
            int changed;
            IReadOnlyList<string> failures;
            try
            {
                (changed, failures) = await ApplyAsync(source, changes, ended, back, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // Also when the hub stops in the middle
                if (ended.Count + back.Count > 0)
                {
                    await RecordAsync(ended, back).ConfigureAwait(false);
                }
            }

            state.Failures = failures;
            if (changes.Count > 0)
            {
                LogChanged(changed, changes.Count, failures);
            }
        }
        finally
        {
            _place.Release();
        }
    }

    public override void Dispose()
    {
        _place.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var wait = _firstWait;
        while (!stoppingToken.IsCancellationRequested)
        {
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
            {
                limit.CancelAfter(wait);
                try
                {
                    await _signals.Reader.ReadAsync(limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Nobody changed anything for an hour, or the hub stops
                }
            }

            if (stoppingToken.IsCancellationRequested)
            {
                return;
            }

            wait = _interval;
            try
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            // An error that leaves this method would stop the whole hub
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                state.Failures = [ex is PluginFailureException ? ex.Message : "The builds could not be read."];
                LogFailure(ex);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    // It is done already, so neither a stop nor a failure may look like one of the change
    private async Task RecordAsync(IReadOnlyCollection<LinkTarget> ended, IReadOnlyCollection<LinkTarget> back)
    {
        try
        {
            await times.RecordRoundAsync(ended, back, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when ((ex is DbUpdateException or UnknownOutcomeException) || SignInSetup.IsFromDatabase(ex))
        {
            LogMissing(ex, string.Join(", ", ended.Select(x => x.Path)), string.Join(", ", back.Select(x => x.Path)));
        }
    }

    private async Task<(int Changed, IReadOnlyList<string> Failures)> ApplyAsync(InventorySource source, IReadOnlyList<ProjectChange> changes, List<LinkTarget> ended, List<LinkTarget> back, CancellationToken cancellationToken)
    {
        var changed = 0;
        var failures = new List<string>();
        var isMissing = false;
        var failuresInARow = 0;
        using var last = new CancellationTokenSource();
        using var stop = cancellationToken.Register(() => last.CancelAfter(LastWait));
        var isAfterReturns = false;
        foreach (var uuid in _failures.Keys.Except(changes.Select(x => x.Project.Uuid)).ToList())
        {
            _failures.Remove(uuid);
        }

        foreach (var change in changes.OrderBy(x => !x.Returns).ThenBy(x => _failures.GetValueOrDefault(x.Project.Uuid)).ToList())
        {
            // The others have their own count, or returns that always fail would keep them waiting forever
            if (!change.Returns && !isAfterReturns)
            {
                isAfterReturns = true;
                failuresInARow = 0;
            }

            // What returns was tried before the first end. When something that is needed stayed inactive, too much is better than too little
            if ((failuresInARow == MaximumFailuresInARow) || (change.Ends && isMissing))
            {
                continue;
            }

            var build = ExpiryRecord.CreateTarget(change.Project);
            try
            {
                // It reads a build and writes it back. An upload of a newer one in between would lose that it is the latest
                using var turn = await uploads.WaitForUploadsAsync(cancellationToken).ConfigureAwait(false);
                var refusal = await source.Container.MarkBuildAsync(source.Plugin, change.Project.Uuid, change.Tags.Order(StringComparer.Ordinal), change.IsActive, change.IsRetired, change.Ends ? last.Token : cancellationToken).ConfigureAwait(false);
                failuresInARow = 0;
                _failures.Remove(change.Project.Uuid);
                if (refusal == null)
                {
                    changed++;
                    // Whoever retired something is in the audit log already
                    if (change.Ends && !change.IsRetired)
                    {
                        ended.Add(build);
                    }
                    else if (change.Returns)
                    {
                        back.Add(build);
                    }
                }
                else
                {
                    failures.Add($"{change.Project}: {refusal}");
                    isMissing |= change.Returns;
                }
            }
            catch (OperationCanceledException) when (last.IsCancellationRequested)
            {
                LogUnknown(build.Path);
                throw;
            }
            catch (PluginFailureException ex)
            {
                failures.Add($"{change.Project}: {ex.Message}");
                _failures[change.Project.Uuid] = ++_lastFailure;
                failuresInARow++;
                isMissing |= change.Returns;
                if (change.Ends && !change.IsRetired)
                {
                    _maybeEnded = [.. _maybeEnded, build];
                }
            }
        }

        return (changed, failures);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Changed} of {Planned} builds were changed in Dependency-Track to say where they are in use. {Failures}")]
    private partial void LogChanged(int changed, int planned, IReadOnlyList<string> failures);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Vardhall stopped before Dependency-Track said whether {Build} is inactive now, so the audit log has no entry about it.")]
    private partial void LogUnknown(string build);

    [LoggerMessage(Level = LogLevel.Error, Message = "The audit log misses an entry, because the database did not take it. Inactive now: {Ended}. Active again: {Back}")]
    private partial void LogMissing(Exception exception, string ended, string back);

    [LoggerMessage(Level = LogLevel.Error, Message = "Dependency-Track was not told which builds are in use. It is tried again in an hour.")]
    private partial void LogFailure(Exception exception);
}

/// <summary>What the last round of <see cref="LinkWorker"/> could not do.</summary>
internal sealed class LinkState
{
    private volatile IReadOnlyList<string> _failures = [];

    public IReadOnlyList<string> Failures
    {
        get => _failures;
        set => _failures = value;
    }
}
