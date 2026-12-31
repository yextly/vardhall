using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Decisions;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Hub.Views;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>Where exceptions count, in every combination of a few places. Without a host.</summary>
public sealed class ExceptionPlacesTests
{
    private static readonly DateOnly _today = new(2026, 1, 1);
    private static readonly SupportRelease _release = new() { Version = "1", Name = "1", Security = new SupportEnd(null, true), LatestVersion = "", Source = "Invented dates" };
    private static readonly SupportProduct _quill = new() { Id = "quill", Name = "Quill", Keys = [], Releases = [_release] };
    private static readonly ComponentName _component = new() { Name = "Quill", Version = "1.0", Purl = "pkg:nuget/Quill@1.0" };

    private static readonly HubProject _application = new() { Uuid = Guid.NewGuid(), Name = "Orders", Version = "1", IsContainer = false, IsLatest = false, IsActive = true, Tags = [], LastImport = DateTimeOffset.UnixEpoch };
    private static readonly HubProject _vm = _application with { Uuid = Guid.NewGuid(), Name = "web-01", Version = null, IsVm = true };

    private static readonly HubProject[] _projects = [_application, _vm];
    private static readonly LinkTarget _orders = new(ItemKind.Application, "Orders", "1");

    // Each of them is there or not
    private static readonly (string Place, LinkTarget Target)[] _links =
    [
        ("east", Vm("web-01")), ("north", Vm("web-01")), ("cluster-1", Vm("web-01")),
        ("east", Vm("web-02")), ("north", Vm("web-02")),
        ("east", new(ItemKind.Cluster, "cluster-1", null)), ("north", new(ItemKind.Cluster, "cluster-1", null)),
        ("web-01", _orders), ("web-02", _orders), ("east", _orders), ("cluster-1", _orders),
    ];

    private static readonly string[] _vms = ["web-01", "web-02"];
    private static readonly string[] _names = ["east", "north", "cluster-1", "web-01"];

    [Fact]
    public void WhatIsCoveredAlwaysHasItsExceptionAndNoOpenEnvironment()
    {
        var states = 0;
        for (var links = 0; links < 1 << _links.Length; links++)
        {
            var there = _links.Where((_, i) => (links & (1 << i)) != 0).ToList();
            var snapshot = new Snapshot(DateTimeOffset.UnixEpoch, new InventoryAnswer([_application, _vm], []), [], isComplete: true, [], [.. there.GroupBy(x => x.Place, x => x.Target).Select(x => CreatePlace(x.Key, x))], []);
            var report = CreateReport();
            for (var named = 1; named < 1 << _names.Length; named++)
            {
                // One for each name, and one for all of them, have to cover the same
                List<string> names = [.. _names.Where((_, i) => (named & (1 << i)) != 0)];
                SupportException[] apart = [.. names.Select((x, i) => CreateException(_today.AddDays(i), x))];
                foreach (var project in _projects)
                {
                    var text = $"{project} with {string.Join(", ", there.Select(x => $"{x.Place}: {x.Target.Name}"))} and exceptions for {string.Join(", ", names)}";
                    var cover = ExceptionRules.FindCover(snapshot, project, apart);
                    Check(project, there, names, snapshot.GetEnvironments(project), cover, text);
                    Assert.Equal(cover.Places, ExceptionRules.FindCover(snapshot, project, [CreateException(_today, [.. names])]).Places);
                    states++;
                }

                var list = SupportViews.GetList(snapshot, report, apart, null, null, toFix: false, isTolerated: false, take: 10);
                var covers = _projects.Select(x => ExceptionRules.FindCover(snapshot, x, apart)).Where(x => x.Places.Count > 0).ToList();
                Assert.Equal(covers.Count == 0 ? null : covers.SelectMany(x => x.Exceptions).Min(ExceptionRules.GetLastDay), list.Items.SingleOrDefault(x => x.Tolerated != null)?.Tolerated!.LastDay);
            }
        }

        Assert.Equal((1 << _links.Length) * 15 * 2, states);
    }

    private static void Check(HubProject project, List<(string Place, LinkTarget Target)> links, List<string> names, IReadOnlyList<string> places, Cover cover, string text)
    {
        // A cluster is around a VM together with its environments
        List<string> FindAround(string vm) => [.. links.Where(x => x.Target.Name == vm).SelectMany(x => links.Where(l => l.Target.Name == x.Place).Select(l => l.Place).Append(x.Place)).Distinct()];

        Assert.True(cover.Places.All(places.Contains), text);
        Assert.True((cover.Places.Count > 0) == (cover.Exceptions.Count > 0), text);
        foreach (var place in places)
        {
            string[] vms = project.IsVm ? ["web-01"] : [.. _vms.Where(x => links.Contains((x, _orders)))];
            var isVm = place.StartsWith("web-", StringComparison.Ordinal);
            var here = vms.Where(x => isVm ? x == place : FindAround(x).Contains(place)).ToList();
            var environments = here.SelectMany(FindAround).Where(x => isVm || (x != "cluster-1")).ToList();
            var isAccepted = environments.TrueForAll(names.Contains) && (isVm && (environments.Count > 0) || names.Contains(place));

            Assert.True(isAccepted == cover.Places.Contains(place), $"{place}: {text}");
            Assert.True(!isAccepted || cover.Exceptions.Any(x => environments.Append(place).Contains(x.Environments[0])), $"{place}: {text}");
        }
    }

    private static LinkTarget Vm(string name) => new(ItemKind.Vm, name, null);

    private static Place CreatePlace(string name, IEnumerable<LinkTarget> targets) => new()
    {
        Kind = name.StartsWith("web-", StringComparison.Ordinal) ? ItemKind.Vm : name == "cluster-1" ? ItemKind.Cluster : ItemKind.Environment,
        Name = name,
        IsKindKnown = true,
        Links = [.. targets.Select(x => new PlaceLink { Target = x, DataFrom = null, RenewedAt = default, RenewedBy = "", EndsAt = default })],
    };

    private static SupportException CreateException(DateOnly last, params string[] names) => new()
    {
        Id = Guid.NewGuid(),
        Product = "quill",
        Line = "1",
        Name = "Quill 1",
        Environments = [.. names],
        IsEverywhere = false,
        Cause = ExceptionCause.Obligation,
        Responsible = "Ada",
        Measures = "none",
        RequiredUntil = last,
        ReviewOn = last,
        MadeBy = "ada",
        MadeAt = default,
    };

    private static SupportReport CreateReport()
    {
        var matches = new BuildMatches([(_component, new SupportMatch(_quill, _release))], [], [], [], []);
        return new SupportReport(true, [], new Dictionary<Guid, BuildMatches> { [_application.Uuid] = matches, [_vm.Uuid] = matches }, true, new Dictionary<FindingUse, int>(), new Dictionary<FindingUse, int>(), _today, 90, null, [], [], [])
        {
            IsCertain = true,
            DateProblems = [],
            Unread = new Dictionary<Guid, string?>(),
        };
    }
}
