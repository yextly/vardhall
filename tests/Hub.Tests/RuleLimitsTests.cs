using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Rules;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What no rule sets aside, asked without one.</summary>
public sealed class RuleLimitsTests
{
    private const string Number = "CVE-2026-1";
    private const string Advisory = "GHSA-aaaa-bbbb-cccc";

    private static readonly Guid _build = Guid.NewGuid();

    [Theory]
    [InlineData("LOW", 0.099, true)]
    [InlineData("LOW", 0.1, false)]
    // Not urgent, however bad it would be
    [InlineData("CRITICAL", 0.0099, true)]
    [InlineData("CRITICAL", 0.01, false)]
    [InlineData("HIGH", 0.01, false)]
    [InlineData("MEDIUM", 0.01, true)]
    [InlineData("INFO", 0.001, true)]
    public void WhatIsUrgentIsNotAllowed(string severity, double likelihood, bool expected) =>
        Assert.Equal(expected, Allows([Create(severity, likelihood)]));

    [Theory]
    [InlineData(null, 0.001, false)]
    [InlineData("UNASSIGNED", 0.001, false)]
    [InlineData("LOW", null, false)]
    [InlineData("LOW", 0.001, null)]
    [InlineData("LOW", 0.001, true)]
    public void WhatIsNotKnownOrUsedByAttackersIsNotAllowed(string? severity, double? likelihood, bool? isExploited) =>
        Assert.False(Allows([Create(severity, likelihood, isExploited)]));

    [Theory]
    [InlineData(0.05, false)]
    [InlineData(0.005, true)]
    public void TwoSourcesAreUrgentTogether(double likelihood, bool expected)
    {
        Assert.Equal(expected, Allows([Create("HIGH", 0.005), Create("LOW", likelihood)]));
        // One of them knows only the other number
        Assert.Equal(expected, Allows([Create("HIGH", 0.005, names: [Number, Advisory]), Create("LOW", likelihood, names: [Advisory])]));
        Assert.Equal(expected, Allows([Create("HIGH", 0.005, names: [Advisory]), Create("LOW", likelihood, names: [Number, Advisory])]));
    }

    /// <summary>One in five records of Debian has no severity.</summary>
    [Theory]
    [InlineData("DEBIAN-CVE-2026-1", false, true)]
    [InlineData("DEBIAN-CVE-2026-1", null, false)]
    [InlineData("DEBIAN-CVE-2026-1", true, false)]
    [InlineData(Advisory, false, false)]
    public void ADistributionWithoutASeverityKeepsOnlyItsOwnFindingOpen(string number, bool? isExploited, bool expected)
    {
        Finding[] findings = [Create("LOW", 0.001), Create(null, null, isExploited, names: [number, Number])];
        var limits = RuleLimits.Create(findings, new HashSet<string>(), new HashSet<Guid> { _build }, InstanceLimits.Default);

        Assert.Equal([expected, false], findings.Select(limits.Allow));
        Assert.Equal([expected, false], findings.Select(QuietSet.Create(findings, CheckMode.On, limits, InstanceLimits.Default.LowRiskLikelihood).Matches));
    }

    [Fact]
    public void ABuildThatASourceDidNotLookAtIsNotAllowed()
    {
        var finding = Create("LOW", 0.001);

        Assert.True(RuleLimits.Create([finding], new HashSet<string>(), new HashSet<Guid> { _build }, InstanceLimits.Default).Allow(finding));
        Assert.False(RuleLimits.Create([finding], new HashSet<string>(), new HashSet<Guid> { Guid.NewGuid() }, InstanceLimits.Default).Allow(finding));
    }

    [Theory]
    [InlineData(Number)]
    [InlineData(Advisory)]
    public void WhatAttackersUsedOnceIsNotAllowed(string attacked)
    {
        Finding[] findings = [Create("LOW", 0.001, names: [Number, Advisory]), Create("LOW", 0.001, names: [Advisory]), Create("LOW", 0.001, names: ["CVE-2026-2"])];
        var limits = RuleLimits.Create(findings, new HashSet<string> { attacked }, new HashSet<Guid> { _build }, InstanceLimits.Default);

        Assert.Equal([false, false, true], findings.Select(limits.Allow));
        Assert.Equal([true, true, false], findings.Select(limits.WasAttacked));
    }

    /// <summary>Whether all of them are allowed. They are never allowed one by one.</summary>
    private static bool Allows(IReadOnlyList<Finding> findings)
    {
        var limits = RuleLimits.Create(findings, new HashSet<string>(), new HashSet<Guid> { _build }, InstanceLimits.Default);
        return Assert.Single(findings.Select(limits.Allow).Distinct());
    }

    private static Finding Create(string? severity, double? likelihood, bool? isExploited = false, string[]? names = null) => new()
    {
        Project = _build,
        Component = new ComponentName { Name = "Quill", Version = "1.0" },
        Vulnerability = new Vulnerability { Id = Vulnerability.ChooseId(names ?? [Number]), Name = (names ?? [Number])[0], Names = names ?? [Number], Source = "x", Severity = severity, Likelihood = likelihood, IsExploited = isExploited },
    };
}
