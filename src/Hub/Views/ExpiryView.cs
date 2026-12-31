using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Expiry;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Views;

/// <summary>What ends soon, and what would be over already.</summary>
internal static class ExpiryView
{
    /// <param name="snapshot">The builds.</param>
    /// <param name="plan">Newer than the one of the reading, because somebody can have changed the mode since then.</param>
    public static ExpiryInfo Create(Snapshot snapshot, ExpiryPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        return new ExpiryInfo
        {
            Mode = plan.Record.Mode,
            ChangedBy = plan.Record.ChangedBy,
            ChangedAt = plan.Record.ChangedAt,
            HasStarted = plan.Record.StartedAt != null,
            Reports = CreateReports(snapshot, plan.Links.Where(x => x.State != EndState.Live)),
            Builds = [.. FindEnding(plan)
                .OrderBy(x => x.EndsAt)
                .ThenBy(x => x.Project.ToString(), StringComparer.OrdinalIgnoreCase)
                .Select(x => new EndingBuild(snapshot.CreateLink(x.Project), x.EndsAt!.Value, x.State))],
            Kept = [.. plan.Builds.Where(x => (x.Doubt != null) && x.Project.IsActive)
                .OrderBy(x => x.Project.ToString(), StringComparer.OrdinalIgnoreCase)
                .Select(x => new KeptBuild(snapshot.CreateLink(x.Project), x.Doubt!))],
        };
    }

    /// <returns>Null when it is not known.</returns>
    public static IReadOnlyList<ReportedItem>? GetReports(Snapshot snapshot, string place, ItemKind? kind = null) =>
        snapshot.Expiry is { } plan ? CreateReports(snapshot, plan.Links.Where(x => (x.Place.Name == place) && ((kind == null) || (x.Place.Kind == kind)))) : null;

    /// <summary>The active ones, because an inactive one ended already.</summary>
    public static IEnumerable<BuildEnd> FindEnding(ExpiryPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Builds.Where(x => (x.State != EndState.Live) && x.Project.IsActive);
    }

    public static BuildTimes? GetTimes(Snapshot snapshot, HubProject project) =>
        project.IsActive && (snapshot.Expiry?.Find(project) is { } end) ? new BuildTimes(end.EndsAt, end.State, end.Doubt) : null;

    private static IReadOnlyList<ReportedItem> CreateReports(Snapshot snapshot, IEnumerable<LinkEnd> links)
    {
        var builds = snapshot.Projects.Where(x => !x.IsCluster).ToLookup(x => ExpiryRecord.CreateTarget(x).Key);
        return [.. links
            .OrderBy(x => x.EndsAt)
            .ThenBy(x => x.Place.Name, StringComparer.Ordinal)
            .ThenBy(x => x.Link.Target.Path, StringComparer.Ordinal)
            .Select(x => (End: x, Target: snapshot.Usage.Resolve(x.Place, x.Link.Target)))
            .Select(x => new ReportedItem(x.End.Place.Name, x.Target.Path, (x.Target.Kind == ItemKind.Vm ? snapshot.Usage.FindVm(x.Target) : builds[x.Target.Key].FirstOrDefault()) is { } build ? snapshot.CreateLink(build) : null, x.End.EndsAt, x.End.State, x.End.Link.RenewedAt, x.End.Link.RenewedBy) { Vm = x.End.Place.Kind == ItemKind.Vm ? snapshot.CreateLink(new LinkTarget(ItemKind.Vm, x.End.Place.Name, null)) : null })];
    }
}
