using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Decisions;

/// <summary>What a decision counts for.</summary>
internal static class DecisionRules
{
    /// <param name="decision">The decision.</param>
    /// <param name="project">The build with the finding.</param>
    /// <param name="finding">The finding.</param>
    /// <param name="shared">The numbers that belong to several CVE numbers.</param>
    public static bool Covers(Decision decision, HubProject project, Finding finding, IReadOnlySet<string> shared) => IsAbout(decision, finding, shared) && Includes(decision, project);

    /// <summary>Whether it is the same problem in the same version of the component, whichever source reports it.</summary>
    public static bool IsAbout(Decision decision, Finding finding, IReadOnlySet<string> shared) =>
        (decision.Component == finding.Component.Key)
        && (IsSame(decision.Vulnerability, finding.Vulnerability.Id)
            // A problem can get its CVE number after the decision. With two of them, each is a problem that nobody decided about yet
            || (!Vulnerability.IsCve(decision.Vulnerability) && (!Vulnerability.IsCve(finding.Vulnerability.Id) || !shared.Contains(decision.Vulnerability)) && finding.Vulnerability.Names.Any(x => IsSame(x, decision.Vulnerability))));

    public static DecisionState GetState(Decision decision, DateOnly today) =>
        decision.UndoneAt != null ? DecisionState.Undone
        : decision.EndsOn < today ? DecisionState.Ended
        : DecisionState.Active;

    /// <summary>Whether it still counts when attackers use the vulnerability. Nobody accepts a risk that became much higher later.</summary>
    public static bool Counts(Decision decision, bool isExploited) => (decision.Kind != DecisionKind.RiskAccepted) || KnowsAttackers(decision, isExploited);

    /// <summary>Whether the person knew what is known about attackers. What was seen once stays, also when the sources do not say it any more.</summary>
    public static bool KnowsAttackers(Decision decision, bool isExploited) => decision.WasExploited || (!isExploited && (decision.AttackedAt == null));

    private static bool Includes(Decision decision, HubProject project) => decision.Scope switch
    {
        DecisionScope.Everywhere => true,
        DecisionScope.Product => IsProduct(decision, project),
        DecisionScope.Build => IsProduct(decision, project) && (decision.Version == (project.Version ?? "")),
        // Never hides more than it should
        _ => false,
    };

    private static bool IsProduct(Decision decision, HubProject project) => (decision.IsContainer == project.IsContainer) && (decision.IsCluster == project.IsCluster) && (decision.IsVm == project.IsVm) && !project.IsBundle
        // As in the key of the product
        && string.Equals(decision.Product, project.Name, project.IsCluster ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private static bool IsSame(string? one, string? other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);
}
