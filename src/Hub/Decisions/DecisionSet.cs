using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Decisions;

/// <summary>The decisions, which of them count today, and what they remember about attackers.</summary>
internal sealed class DecisionSet
{
    // By component and then by number, because one component can have many decisions and many vulnerabilities
    private readonly Dictionary<string, ILookup<string, Decision>> _all;
    private readonly Dictionary<string, ILookup<string, Decision>> _attacked;
    private readonly DateOnly _today;

    /// <param name="decisions">Also the ones that ended, because they can replace an older one, and the undone ones that know of attackers.</param>
    /// <param name="today">In UTC.</param>
    public DecisionSet(IReadOnlyCollection<Decision> decisions, DateOnly today)
    {
        _all = Sort(decisions.Where(x => x.UndoneAt == null));
        // Who undoes a decision does not say that the attacks were wrong
        _attacked = Sort(decisions.Where(x => x.WasExploited || (x.AttackedAt != null)));
        _today = today;
    }

    /// <summary>The ones that count for a finding.</summary>
    public IEnumerable<Decision> Find(Snapshot snapshot, Finding finding) =>
        Get(_all, finding).Where(x => (DecisionRules.GetState(x, _today) == DecisionState.Active)
            && snapshot.Covers(x, finding)
            && DecisionRules.Counts(x, snapshot.IsExploited(finding))
            && !IsReplaced(x, snapshot, finding));

    /// <summary>Whether attackers used it once, also when the sources do not say it any more.</summary>
    public bool RemembersAttacks(Snapshot snapshot, Finding finding) =>
        Get(_attacked, finding).Any(x => snapshot.Covers(x, finding));

    /// <summary>Whether somebody decided again after attackers started to use it. The older decision does not come back when the newer one ends.</summary>
    public bool IsReplaced(Decision decision, Snapshot snapshot, Finding finding) =>
        !decision.WasExploited
        && Get(_all, finding).Any(x => (x.MadeAt > decision.MadeAt) && (x.WasExploited || (x.MadeAt >= decision.AttackedAt)) && snapshot.Covers(x, finding));

    private static Dictionary<string, ILookup<string, Decision>> Sort(IEnumerable<Decision> decisions) =>
        decisions.GroupBy(x => x.Component, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.ToLookup(d => d.Vulnerability, StringComparer.OrdinalIgnoreCase), StringComparer.Ordinal);

    // Those under one of its numbers. Whether they are about it is another question
    private static IEnumerable<Decision> Get(Dictionary<string, ILookup<string, Decision>> decisions, Finding finding) =>
        decisions.TryGetValue(finding.Component.Key, out var numbers) ? finding.Vulnerability.Names.Append(finding.Vulnerability.Id).Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(x => numbers[x]) : [];
}
