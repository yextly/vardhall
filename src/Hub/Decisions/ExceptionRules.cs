using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Decisions;

/// <param name="Exceptions">The ones that count in at least one place, or everywhere.</param>
/// <param name="Places">The environments, clusters and VMs where they count.</param>
internal sealed record Cover(IReadOnlyList<SupportException> Exceptions, IReadOnlyList<string> Places)
{
    public static Cover None { get; } = new([], []);
}

/// <summary>What an exception counts for, and until when.</summary>
internal static class ExceptionRules
{
    /// <summary>Without a review in time it ends, also when it is still needed.</summary>
    public static DateOnly GetLastDay(SupportException exception) => exception.RequiredUntil < exception.ReviewOn ? exception.RequiredUntil : exception.ReviewOn;

    public static ExceptionState GetState(SupportException exception, DateOnly today) =>
        exception.ReplacedBy != null ? ExceptionState.Reviewed
        : exception.EndedAt != null ? ExceptionState.Withdrawn
        : GetLastDay(exception) < today ? ExceptionState.Ended
        : ExceptionState.Active;

    /// <summary>Where exceptions count together for a build, and which of them do.</summary>
    /// <param name="snapshot">The reading.</param>
    /// <param name="project">The build.</param>
    /// <param name="exceptions">The ones that count now and are about something in it.</param>
    public static Cover FindCover(Snapshot snapshot, HubProject project, IReadOnlyList<SupportException> exceptions)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(exceptions);

        if (exceptions.Count == 0)
        {
            return Cover.None;
        }

        var covered = snapshot.GetEnvironments(project)
            .Select(x => (Place: x, Needed: snapshot.Usage.FindNeeded(project, x)))
            .Where(x => x.Needed.All(n => exceptions.Any(e => Includes(e, n))))
            .ToList();
        return new Cover([.. exceptions.Where(x => x.IsEverywhere || covered.Exists(c => c.Needed.Any(n => Includes(x, n))))], [.. covered.Select(x => x.Place)]);
    }

    public static bool Includes(SupportException exception, string environment) => exception.IsEverywhere || exception.Environments.Contains(environment, StringComparer.OrdinalIgnoreCase);
}
