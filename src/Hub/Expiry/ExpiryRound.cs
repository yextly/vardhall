using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Expiry;

/// <summary>Looks regularly at what ends, and announces it. What is over becomes inactive in <see cref="ActivityPlanner"/>.</summary>
internal sealed partial class ExpiryRound(IExpiryStore store, LimitCache limits, TimeProvider clock, ILogger<ExpiryRound> logger)
{
    /// <summary>A round comes every hour. After a longer time, Vardhall was stopped or could not read the builds.</summary>
    private static readonly TimeSpan _longestPause = TimeSpan.FromHours(3);

    /// <summary>Dependency-Track deletes a retired build after some weeks. The build before it still must not take its place, and one reading can miss it.</summary>
    private static readonly TimeSpan _memory = TimeSpan.FromDays(365);

    // Until a round succeeds, because the builds can still be away
    private bool _wasPaused;

    /// <summary>Has to come before the builds and links are read, because it changes them.</summary>
    public async Task PrepareAsync(CancellationToken cancellationToken)
    {
        var record = await store.GetAsync(cancellationToken).ConfigureAwait(false);
        if ((record.LastRoundAt is not { } last) || (clock.GetUtcNow() - last <= _longestPause))
        {
            return;
        }

        _wasPaused |= await store.DelayAnnouncementsAsync(last, (await limits.GetAsync(cancellationToken).ConfigureAwait(false)).ExpiryWarning, cancellationToken).ConfigureAwait(false);
    }

    /// <param name="snapshot">The builds as they are now.</param>
    /// <param name="cancellationToken">Stops it.</param>
    public async Task RunAsync(Snapshot snapshot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var plan = snapshot.Expiry!;
        var (record, now) = (plan.Record, clock.GetUtcNow());
        // Without any build, it is more likely that Dependency-Track shows none by mistake. The time until it does is a pause
        if ((snapshot.Projects.Count == 0) && (record.Builds.Count > 0))
        {
            LogNoBuilds();
            return;
        }

        if (!record.HasRetirements)
        {
            await store.TakeOverRetirementsAsync(RetireService.FindMarked(snapshot), now + snapshot.Limits.ExpiryWarning, cancellationToken).ConfigureAwait(false);
        }

        var current = snapshot.Limits;
        var withoutTime = snapshot.Projects.Where(x => x.IsActive && ExpiryRecord.CanEnd(x) && (record.Find(x) == null)).Select(ExpiryRecord.CreateTarget).ToList();
        if (withoutTime.Count > 0)
        {
            await store.AddAsync(withoutTime, now + current.Expiry, cancellationToken).ConfigureAwait(false);
        }

        if (record.StartedAt == null)
        {
            await store.StartAsync(now + current.Expiry, cancellationToken).ConfigureAwait(false);
            LogStarted(withoutTime.Count, current.Expiry.Days);
            return;
        }

        // Those that got their time above are not announced in this round
        var links = plan.Links.Select(x => new LinkAnnouncement(x.Place.Name, x.Link, x.State == EndState.Live ? null : x.Link.AnnouncedAt ?? now)).Where(x => x.At != x.Link.AnnouncedAt).ToList();
        var builds = plan.Builds.Where(x => x.Time != null).Select(x => new BuildAnnouncement(x.Time!, x.State == EndState.Live ? null : x.Time!.AnnouncedAt ?? now)).Where(x => x.At != x.Time.AnnouncedAt).ToList();
        // A tag of an earlier version can be on one without an SBOM, and that has no time of its own
        var known = snapshot.Projects.ToLookup(x => (record.Find(x)?.Build ?? ExpiryRecord.CreateTarget(x)).Key);
        var gone = record.Builds.Values.Where(x => ((x.RetiredAt + _memory ?? x.EndsAt) < now) && !known[x.Build.Key].Any(p => (x.RetiredAt != null) || p.IsCluster || p.IsVm || ExpiryRecord.CanEnd(p))).ToList();
        var over = plan.Links.Where(x => (x.State == EndState.Over) && (x.EndsAt > record.LastRoundAt)).ToList();
        await store.FinishRoundAsync(links, builds, gone, over, plan.At, cancellationToken).ConfigureAwait(false);

        if (_wasPaused)
        {
            _wasPaused = false;
            LogPaused(plan.Builds.Count(x => (x.State != EndState.Live) && x.Project.IsActive), plan.Links.Count(x => x.State != EndState.Live), current.ExpiryWarning.Days);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The time of {Builds} active builds and of all links started. Each of them counts for {Days} days.")]
    private partial void LogStarted(int builds, int days);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dependency-Track shows no build at all, although there were some before. Nothing ends until it does. Does the key of the plugin still have access to them?")]
    private partial void LogNoBuilds();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Vardhall was stopped, or could not read the builds, for some hours or more. {Builds} builds and {Links} links end soon or are over. All of them are announced for {Days} days before one ends.")]
    private partial void LogPaused(int builds, int links, int days);
}
