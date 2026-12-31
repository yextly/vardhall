using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Rules;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What a rule matches, asked without a host.</summary>
public sealed class RuleMatcherTests
{
    private const string Number = "CVE-2026-1";

    private static readonly Guid _build = Guid.NewGuid();
    private static readonly DateOnly _today = new(2026, 1, 1);

    /// <summary>One for each condition and each limit, so a new condition cannot forget one.</summary>
    public static TheoryData<string> Conditions => [.. _conditions.Keys];

    private static readonly Dictionary<string, RuleScope> _conditions = new()
    {
        ["likelihood"] = SetAside() with { LikelihoodBelowPercent = 9 },
        ["kind"] = SetAside() with { ComponentTypes = ["deb"] },
        ["name"] = SetAside() with { ComponentNames = ["linux-*"] },
        ["all"] = SetAside() with { LikelihoodBelowPercent = 9, ComponentTypes = ["deb"], ComponentNames = ["linux-*"], Products = [new() { Kind = BuildKind.Container, Name = "registry.example/shop" }], IsEverywhere = false },
    };

    [Theory]
    [MemberData(nameof(Conditions))]
    public void NoConditionGoesPastALimit(string name)
    {
        var scope = _conditions[name] with { HighestSeverity = Severity.Critical };
        Assert.Equal((1, 0), Count(scope, Create()));
        Assert.Equal((1, 0), Count(scope, Create(severity: "CRITICAL", likelihood: 0.0099)));

        // What attackers use, or used once
        Assert.Equal((0, 0), Count(scope, Create(isExploited: true)));
        Assert.Equal((0, 0), Match(scope, [Create()], attacked: Number));
        // What is urgent, also when two sources say it together
        Assert.Equal((0, 0), Count(scope, Create(severity: "CRITICAL", likelihood: 0.01)));
        Assert.Equal((0, 0), Count(scope, Create(likelihood: 0.1)));
        Assert.Equal((0, 0), Count(scope, Create(severity: "HIGH", likelihood: 0.005), Create(likelihood: 0.05)));
        // What is not known
        Assert.Equal((0, 1), Count(scope, Create(severity: null)));
        Assert.Equal((0, 1), Count(scope, Create(likelihood: null)));
        Assert.Equal((0, 1), Count(scope, Create(isExploited: null)));
        // A build that a source did not look at
        Assert.Equal((0, 1), Match(scope, [Create()], isChecked: false));
    }

    /// <summary>Two plugins found the same in one build. Without this, one of them would be urgent and the other one set aside.</summary>
    [Fact]
    public void UrgentWinsAlsoWhenAPluginNamesTheComponentDifferently()
    {
        Finding[] findings = [Create(), Create(component: "headers")];
        StoredRule urgent = CreateRule("Urgent"), quiet = CreateRule("Quiet");

        var set = OwnRuleSet.Create(CreateMatcher(findings, null, true), [(urgent, new() { Effect = RuleEffect.Urgent, ComponentNames = ["linux-*"], IsEverywhere = true }), (quiet, _conditions["kind"])]);

        Assert.All(findings, x => Assert.Equal((urgent, 0, 1), (Assert.Single(set.FindUrgent(x)), set.FindSetAside(x).Count, set.FindMatching(x).Count)));

        static StoredRule CreateRule(string name) => new() { Id = Guid.NewGuid(), Name = name, Reason = "x", Mode = StoredRule.On, Scope = "", ChangedBy = "x", ChangedAt = DateTimeOffset.UnixEpoch };
    }

    [Fact]
    public void EveryConditionHasToSayYes()
    {
        var scope = SetAside() with { ComponentTypes = ["deb"], ComponentNames = ["linux-*"] };

        Assert.Equal((1, 0), Count(scope, Create()));
        Assert.Equal((0, 0), Count(scope, Create(component: "openssl")));
        Assert.Equal((0, 0), Count(scope, Create(purl: "pkg:rpm/linux-libc-dev@6.8")));
        // Without a package URL nobody knows its kind
        Assert.Equal((0, 0), Count(scope, Create(purl: null)));
        Assert.Equal((0, 0), Count(scope, Create(severity: "HIGH")));
        Assert.Equal((1, 0), Count(scope with { ComponentTypes = ["rpm", "DEB"] }, Create()));
    }

    [Theory]
    [InlineData("linux-*", "linux-libc-dev", true)]
    [InlineData("LINUX-*", "linux-libc-dev", true)]
    [InlineData("linux", "linux-libc-dev", false)]
    [InlineData("log?j", "log4j", true)]
    [InlineData("org.example/*", "org.example/core", true)]
    [InlineData("core", "org.example/core", false)]
    // Nothing is read as a regular expression
    [InlineData("(a+)+", "(a+)+", true)]
    [InlineData("(a+)+", "aaaa", false)]
    [InlineData("linux.libc", "linux-libc", false)]
    public void ANameCanHaveStars(string pattern, string component, bool expected) =>
        Assert.Equal(expected ? 1 : 0, Count(SetAside() with { ComponentNames = [pattern] }, Create(component: component)).Matching);

    [Fact]
    public void TheWorstValueOfTheLinkedNumbersDecides()
    {
        string[] both = [Number, "GHSA-aaaa-bbbb-cccc"];
        var scope = SetAside() with { ComponentNames = ["linux-*"], LikelihoodBelowPercent = 1 };

        Assert.Equal((2, 0), Count(scope, Create(names: both), Create(names: [both[1]])));
        Assert.Equal((0, 0), Count(scope, Create(names: both), Create(names: [both[1]], severity: "HIGH")));
        Assert.Equal((0, 0), Count(scope, Create(names: both), Create(names: [both[1]], likelihood: 0.02)));
    }

    /// <summary>Two sources have the same number and different values. Both have to be looked at, whichever comes first.</summary>
    [Fact]
    public void TheOrderOfTheSourcesDoesNotMatter()
    {
        foreach (var (mild, worse) in new[] { (Create(), Create(severity: "HIGH")), (Create(), Create(likelihood: 0.02)) })
        {
            var aside = SetAside() with { LikelihoodBelowPercent = 1 };
            var urgent = worse.Vulnerability.Severity == "HIGH" ? Urgent() with { LowestSeverity = Severity.High } : Urgent() with { LikelihoodFromPercent = 1 };

            Assert.Equal((0, 0), Count(aside, mild, worse));
            Assert.Equal((0, 0), Count(aside, worse, mild));
            Assert.Equal((2, 0), Count(urgent, mild, worse));
            Assert.Equal((2, 0), Count(urgent, worse, mild));
        }
    }

    [Theory]
    [InlineData(0.7, 0.007, false)]
    [InlineData(0.7, 0.00699, true)]
    [InlineData(0.3, 0.003, false)]
    public void ALikelihoodIsComparedAsPeopleWriteIt(double percent, double likelihood, bool isBelow)
    {
        Assert.Equal(isBelow ? 1 : 0, Count(SetAside() with { LikelihoodBelowPercent = percent }, Create(likelihood: likelihood)).Matching);
        Assert.Equal(isBelow ? 0 : 1, Count(Urgent() with { LikelihoodFromPercent = percent }, Create(likelihood: likelihood)).Matching);
    }

    /// <summary>A value that is the same as the limit is not below it, whatever a computer makes of the last digit.</summary>
    [Fact]
    public void NoLimitIsWrongByItsLastDigit() =>
        Assert.All(Enumerable.Range(1, 999), x =>
        {
            var finding = Create(likelihood: (double)(x / 10_000m));
            Assert.Equal((0, 0), Count(SetAside() with { LikelihoodBelowPercent = (double)(x / 100m) }, finding));
            Assert.Equal((1, 0), Count(Urgent() with { LikelihoodFromPercent = (double)(x / 100m) }, finding));
        });

    /// <summary>Marking as urgent hides nothing, so one value that is known is enough.</summary>
    [Fact]
    public void ToMarkAsUrgentTheWorstKnownValueDecides()
    {
        var scope = Urgent() with { LowestSeverity = Severity.High };

        Assert.Equal((2, 0), Count(scope, Create(severity: "HIGH"), Create(severity: null)));
        Assert.Equal((0, 0), Count(scope, Create(severity: "LOW"), Create(severity: null)));
        Assert.Equal((0, 1), Count(scope, Create(severity: null)));
        Assert.Equal((0, 1), Count(Urgent() with { LikelihoodFromPercent = 1 }, Create(likelihood: null)));
        Assert.Equal((1, 0), Count(Urgent() with { ComponentNames = ["linux-*"] }, Create(severity: null, likelihood: null, isExploited: null)));
        Assert.Equal((1, 0), Match(Urgent() with { ComponentNames = ["linux-*"] }, [Create()], isChecked: false));
    }

    [Theory]
    [InlineData(BuildKind.Container, "registry.example/shop", true)]
    [InlineData(BuildKind.Container, "Registry.example/Shop", true)]
    [InlineData(BuildKind.Container, "other.example/shop", false)]
    [InlineData(BuildKind.Container, "shop", false)]
    [InlineData(BuildKind.Application, "registry.example/shop", false)]
    [InlineData(BuildKind.Vm, "registry.example/shop", false)]
    public void AProductIsItsKindAndItsFullName(BuildKind kind, string name, bool expected) =>
        Assert.Equal(expected ? 1 : 0, Count(SetAside() with { ComponentNames = ["linux-*"], IsEverywhere = false, Products = [new() { Kind = kind, Name = name }] }, Create()).Matching);

    [Fact]
    public void ARuleStillCountsOnItsLastDay()
    {
        var scope = SetAside() with { ComponentNames = ["linux-*"] };

        Assert.Equal((1, 0), Count(scope with { LastDay = _today }, Create()));
        Assert.Equal((0, 0), Count(scope with { LastDay = _today.AddDays(-1) }, Create(), Create(severity: null)));
    }

    /// <summary>Each rule is asked with the same matcher in another order.</summary>
    [Fact]
    public void TheOrderOfTheRulesDoesNotMatter()
    {
        Finding[] findings = [Create(), Create(component: "openssl", names: ["CVE-2026-2"]), Create(severity: "HIGH", names: ["CVE-2026-3"])];
        List<RuleScope> scopes = [.. _conditions.Values, Urgent() with { LowestSeverity = Severity.High }, Urgent() with { ComponentNames = ["open*"] }];
        var (first, second) = (CreateMatcher(findings), CreateMatcher(findings));

        var forward = scopes.ConvertAll(x => first.Match(x).Matching);
        var backward = Enumerable.Reverse(scopes).Select(x => second.Match(x).Matching).Reverse();

        Assert.Equal(forward, backward);
        Assert.Contains(forward, x => x.Count == 2);
    }

    private static RuleScope SetAside() => new() { Effect = RuleEffect.SetAside, HighestSeverity = Severity.Medium, IsEverywhere = true };

    private static RuleScope Urgent() => new() { Effect = RuleEffect.Urgent, IsEverywhere = true };

    private static (int Matching, int Missing) Count(RuleScope scope, params Finding[] findings) => Match(scope, findings);

    private static (int Matching, int Missing) Match(RuleScope scope, Finding[] findings, string? attacked = null, bool isChecked = true)
    {
        var (matching, missing, _) = CreateMatcher(findings, attacked, isChecked).Match(scope);
        return (matching.Count, missing.Count);
    }

    private static RuleMatcher CreateMatcher(Finding[] findings, string? attacked = null, bool isChecked = true)
    {
        var limits = RuleLimits.Create(findings, attacked == null ? [] : new HashSet<string> { attacked }, isChecked ? new HashSet<Guid> { _build } : [], InstanceLimits.Default);
        return new RuleMatcher(findings, findings, limits, _ => new() { Kind = BuildKind.Container, Name = "registry.example/shop" }, _today);
    }

    private static Finding Create(string component = "linux-libc-dev", string? purl = "pkg:deb/ubuntu/linux-libc-dev@6.8", string? severity = "LOW", double? likelihood = 0.001, bool? isExploited = false, string[]? names = null) => new()
    {
        Project = _build,
        Component = new ComponentName { Name = component, Version = "6.8", Purl = purl },
        Vulnerability = new Vulnerability { Id = Vulnerability.ChooseId(names ?? [Number]), Name = (names ?? [Number])[0], Names = names ?? [Number], Source = "x", Severity = severity, Likelihood = likelihood, IsExploited = isExploited },
    };
}
