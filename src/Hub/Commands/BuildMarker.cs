using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.SignIn;

namespace Yextly.Vardhall.Hub.Commands;

/// <summary>Records which builds are in use, and where.</summary>
internal sealed partial class BuildMarker(HubReader reader, IRunningContainers running, IContainerContents contents, IEnvironmentFiles files, TimeProvider clock, IHostApplicationLifetime lifetime, ILogger<BuildMarker> logger) : IDisposable
{
    // A command that lost its connection can start again while the first one still changes builds
    private readonly SemaphoreSlim _place = new(1);

    public async Task<MarkResult> MarkAsync(MarkRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.IsDryRun)
        {
            return await RunAsync(request, cancellationToken).ConfigureAwait(false);
        }

        if (!await _place.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            throw new PluginFailureException("Vardhall is still changing builds for an earlier request. Try again in a few minutes.", canPassByItself: true);
        }

        try
        {
            return await RunAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _place.Release();
        }
    }

    public void Dispose() => _place.Dispose();

    private async Task<MarkResult> RunAsync(MarkRequest request, CancellationToken cancellationToken)
    {
        var source = await reader.GetInventoryAsync(cancellationToken).ConfigureAwait(false);
        // Before the builds. The other way round, a container that comes meanwhile would look gone
        var inside = await contents.GetAsync(cancellationToken).ConfigureAwait(false);
        var (projects, bundles) = await source.Container.ReadCurrentBuildsAsync(source.Plugin, cancellationToken).ConfigureAwait(false);
        var remembered = await running.GetAsync(cancellationToken).ConfigureAwait(false);
        var last = await files.GetAsync(cancellationToken).ConfigureAwait(false);
        var plan = UsagePlanner.Create(projects, bundles, request.Environments, request.Removed, clock.GetUtcNow(), TimeSpan.FromDays(request.MaximumAgeDays), request.DeactivateApplications, remembered, x => last.GetValueOrDefault(DatabaseRunningContainers.Clean(x))?.Timestamp, inside);
        var known = remembered.Select(x => x.Environment).ToHashSet(StringComparer.Ordinal);
        if (!request.IsDryRun)
        {
            // First, because nothing is marked yet when this fails
            await running.SaveAsync(plan.UnknownByEnvironment, plan.FullyKnown, cancellationToken).ConfigureAwait(false);
            await files.ForgetAsync(plan.Gone, cancellationToken).ConfigureAwait(false);
        }

        var (changes, failures) = request.IsDryRun ? (plan.Changes, []) : await ApplyAsync(source, plan.Changes, lifetime.ApplicationStopping).ConfigureAwait(false);

        // Last, and only when all of it worked. Otherwise the pages would show old data with a new day
        if (!request.IsDryRun && (failures.Count == 0))
        {
            try
            {
                await files.SaveAsync(plan.Files, lifetime.ApplicationStopping).ConfigureAwait(false);
            }
            catch (Exception ex) when ((ex is OperationCanceledException or DbUpdateException) || SignInSetup.IsFromDatabase(ex))
            {
                // The sender still has to learn what was changed
                LogNotKept(ex);
                failures = ["The builds were changed, but the time of the files could not be kept, so the pages show an older one or none. It is safe to run it again."];
            }
        }

        if (!request.IsDryRun)
        {
            // The sender does not get the answer when a proxy ended the connection meanwhile
            LogMarked(changes.Count, plan.Changes.Count, failures);
        }

        return new MarkResult
        {
            Changes = [.. changes.Select(x => new MarkedBuild { Build = x.Project.ToString(), IsActive = x.IsActive, Environments = [.. GetEnvironments(x)] })],
            Planned = plan.Changes.Count,
            Failures = failures,
            Problems = plan.Problems,
            AlreadyRemoved = [.. plan.AlreadyRemoved.Where(x => !known.Contains(x))],
            Unknown = [.. plan.Unknown.Select(x => x.ToString())],
            UnknownApplications = [.. plan.UnknownApplications.Select(x => new UnknownApplication { Application = x.Application.ToString(), Container = x.Container.ToString() })],
            Unlinked = [.. plan.Unlinked.Select(x => x.ToString())],
            Empty = [.. plan.Empty.Select(x => x.ToString())],
        };
    }

    // Not with the token of the request. A lost connection would leave a part of the builds as they were
    private static async Task<(IReadOnlyList<ProjectChange> Changed, IReadOnlyList<string> Failures)> ApplyAsync(InventorySource source, IReadOnlyList<ProjectChange> changes, CancellationToken cancellationToken)
    {
        var changed = new List<ProjectChange>();
        var failures = new List<string>();
        var isUsageApplied = true;

        foreach (var change in changes)
        {
            if (!change.IsActive && !isUsageApplied)
            {
                failures.Add("Stopped before making builds inactive, because a build in use could not be changed.");
                break;
            }

            try
            {
                var refusal = await source.Container.MarkBuildAsync(source.Plugin, change.Project.Uuid, GetEnvironments(change), change.IsActive, cancellationToken).ConfigureAwait(false);
                if (refusal == null)
                {
                    changed.Add(change);
                    continue;
                }

                isUsageApplied &= !change.IsActive;
                failures.Add($"{change.Project}: {refusal}");
            }
            catch (PluginFailureException ex)
            {
                failures.Add($"{change.Project}: {ex.Message}");
                failures.Add("Stopped. This last build may have been changed. It is safe to run it again.");
                break;
            }
            catch (OperationCanceledException)
            {
                // What was changed until now still has to be recorded
                failures.Add($"{change.Project}: Vardhall is stopping. This build may have been changed. It is safe to run it again.");
                break;
            }
        }

        return (changed, failures);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The time of the files of the environments could not be kept.")]
    private partial void LogNotKept(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Changed} of {Planned} builds were changed to say where they are in use. {Failures}")]
    private partial void LogMarked(int changed, int planned, IReadOnlyList<string> failures);

    private static IEnumerable<string> GetEnvironments(ProjectChange change) => change.Tags.Select(x => x[UsagePlanner.TagPrefix.Length..]).Order(StringComparer.Ordinal);
}
