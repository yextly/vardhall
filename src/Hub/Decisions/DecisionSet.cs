using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Decisions;

/// <summary>The decisions, which of them count today, and what they remember about attackers.</summary>
internal sealed class DecisionSet
{
    private readonly ILookup<string, Decision> _all;
    private readonly ILookup<string, Decision> _attacked;
    private readonly DateOnly _today;

    /// <param name="decisions">Also the ones that ended, because they can replace an older one, and the undone ones that know of attackers.</param>
    /// <param name="today">In UTC.</param>
    public DecisionSet(IReadOnlyCollection<Decision> decisions, DateOnly today)
    {
        _all = decisions.Where(x => x.UndoneAt == null).ToLookup(x => x.Component, StringComparer.Ordinal);
        // Who undoes a decision does not say that the attacks were wrong
        _attacked = decisions.Where(x => x.WasExploited || (x.AttackedAt != null)).ToLookup(x => x.Component, StringComparer.Ordinal);
        _today = today;
    }

    /// <summary>The ones that count for a finding.</summary>
    public IEnumerable<Decision> Find(Snapshot snapshot, Finding finding) =>
        _all[finding.Component.Key].Where(x => (DecisionRules.GetState(x, _today) == DecisionState.Active)
            && snapshot.Covers(x, finding)
            && DecisionRules.Counts(x, snapshot.IsExploited(finding))
            && !IsReplaced(x, snapshot, finding));

    /// <summary>Whether attackers used it once, also when the sources do not say it any more.</summary>
    public bool RemembersAttacks(Snapshot snapshot, Finding finding) =>
        _attacked[finding.Component.Key].Any(x => snapshot.Covers(x, finding));

    /// <summary>Whether somebody decided again after attackers started to use it. The older decision does not come back when the newer one ends.</summary>
    public bool IsReplaced(Decision decision, Snapshot snapshot, Finding finding) =>
        !decision.WasExploited
        && _all[finding.Component.Key].Any(x => (x.MadeAt > decision.MadeAt) && (x.WasExploited || (x.MadeAt >= decision.AttackedAt)) && snapshot.Covers(x, finding));
}
