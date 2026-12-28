using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Decisions;

/// <summary>What a decision counts for.</summary>
internal static class DecisionRules
{
    public static bool Covers(Decision decision, HubProject project, Finding finding) => IsAbout(decision, finding) && Includes(decision, project);

    /// <summary>Whether it is the same problem in the same version of the component, whichever source reports it.</summary>
    public static bool IsAbout(Decision decision, Finding finding) =>
        (decision.Component == finding.Component.Key)
        && (IsSame(decision.Vulnerability, finding.Vulnerability.Id)
            // A problem can get its CVE number after the decision. Two CVE numbers are always two problems, also when one record names both
            || (!Vulnerability.IsCve(decision.Vulnerability) && finding.Vulnerability.Names.Any(x => IsSame(x, decision.Vulnerability))));

    public static DecisionState GetState(Decision decision, DateOnly today) =>
        decision.UndoneAt != null ? DecisionState.Undone
        : decision.EndsOn < today ? DecisionState.Ended
        : DecisionState.Active;

    private static bool Includes(Decision decision, HubProject project) => decision.Scope switch
    {
        DecisionScope.Everywhere => true,
        DecisionScope.Product => IsProduct(decision, project),
        DecisionScope.Build => IsProduct(decision, project) && (decision.Version == (project.Version ?? "")),
        // Never hides more than it should
        _ => false,
    };

    private static bool IsProduct(Decision decision, HubProject project) => (decision.IsContainer == project.IsContainer) && (decision.IsCluster == project.IsCluster) && !project.IsBundle
        // As in the key of the product
        && string.Equals(decision.Product, project.Name, project.IsCluster ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private static bool IsSame(string? one, string? other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);
}
