using Yextly.Vardhall.Hub.Rules;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What a rule may say. The form, the host and the stored rules have the same checks.</summary>
public sealed class RuleChecksTests
{
    private const string Valid = """{"effect":"SetAside","highestSeverity":"Medium","componentNames":["linux-*"],"isEverywhere":true}""";

    private static readonly DateOnly _today = new(2026, 1, 1);

    [Theory]
    [InlineData(Valid)]
    [InlineData("""{"effect":"SetAside","highestSeverity":"Critical","likelihoodBelowPercent":9.99,"isEverywhere":true,"lastDay":"2025-01-01"}""")]
    [InlineData("""{"effect":"Urgent","lowestSeverity":"Medium","isEverywhere":true}""")]
    [InlineData("""{"effect":"Urgent","lowestSeverity":"Low","componentTypes":["deb"],"isEverywhere":false,"products":[{"kind":"Cluster","name":"moon"}]}""")]
    // This is how the page writes it
    [InlineData("""{"effect":"Urgent","highestSeverity":null,"lowestSeverity":null,"likelihoodFromPercent":0.5,"componentTypes":null,"isEverywhere":true,"products":null}""")]
    public void AWholeRuleIsRead(string text)
    {
        var scope = RuleJson.Read(text);

        Assert.NotNull(scope);
        Assert.Equivalent(scope, RuleJson.Read(RuleJson.Write(scope)), strict: true);
    }

    /// <summary>What is left out would make it match more.</summary>
    [Theory]
    [InlineData("""{"effect":"SetAside","highestSeverity":"Medium","componentNames":["linux-*"],"isEverywhere":true,"environments":["test"]}""")]
    [InlineData("""{"effect":"SetAside","highestSeverity":"Low","highestSeverity":"High","componentNames":["linux-*"],"isEverywhere":true}""")]
    [InlineData("""{"effect":"SetAside","highestSeverity":3,"componentNames":["linux-*"],"isEverywhere":true}""")]
    [InlineData("""{"effect":"SetAside","highestSeverity":"3","componentNames":["linux-*"],"isEverywhere":true}""")]
    [InlineData("""{"effect":"SetAside","highestSeverity":"Low, High","componentNames":["linux-*"],"isEverywhere":true}""")]
    [InlineData("""{"effect":"SetAside","highestSeverity":"Terrible","componentNames":["linux-*"],"isEverywhere":true}""")]
    [InlineData("""{"effect":"Delete","highestSeverity":"Medium","componentNames":["linux-*"],"isEverywhere":true}""")]
    [InlineData("""{"highestSeverity":"Medium","componentNames":["linux-*"],"isEverywhere":true}""")]
    [InlineData("""{"effect":"SetAside","highestSeverity":"Medium","componentNames":["linux-*"]}""")]
    [InlineData("""{"effect":"SetAside","highestSeverity":"Medium","componentNames":[],"isEverywhere":true}""")]
    [InlineData("""{"effect":"SetAside","highestSeverity":"Medium","componentNames":["*"],"isEverywhere":true}""")]
    [InlineData("""{"effect":"SetAside","highestSeverity":"Medium","componentNames":[null],"isEverywhere":true}""")]
    [InlineData("""{"effect":"SetAside","highestSeverity":"Medium","componentNames":["linux-*"],"isEverywhere":true,"products":[{"kind":"Container","name":"shop"}]}""")]
    [InlineData("""{"effect":"SetAside","highestSeverity":"Medium","componentNames":["linux-*"],"isEverywhere":false}""")]
    [InlineData("""{"effect":"SetAside","highestSeverity":"Medium","componentNames":["linux-*"],"isEverywhere":false,"products":[]}""")]
    [InlineData("""{"effect":"SetAside","highestSeverity":"Medium","componentNames":["linux-*"],"isEverywhere":false,"products":[null]}""")]
    [InlineData("""{"effect":"SetAside","highestSeverity":"Medium","componentNames":["linux-*"],"isEverywhere":false,"products":[{"kind":"Bundle","name":"shop"}]}""")]
    [InlineData("""{"effect":"SetAside","highestSeverity":"Medium","componentNames":["linux-*"],"isEverywhere":false,"products":[{"kind":"Container","name":"shop","tag":"1"}]}""")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("")]
    public void WhatIsNotKnownCompletelyIsNotRead(string text) => Assert.Null(RuleJson.Read(text));

    [Fact]
    public void ARuleThatAsksNothingIsRefused()
    {
        var aside = new RuleScope { Effect = RuleEffect.SetAside, HighestSeverity = Severity.Medium, IsEverywhere = true };
        var urgent = new RuleScope { Effect = RuleEffect.Urgent, IsEverywhere = true };

        Assert.Equal([RuleField.Conditions], GetFields(aside));
        Assert.Equal([RuleField.Severity], GetFields(aside with { HighestSeverity = null, ComponentNames = ["a"] }));
        Assert.Equal([RuleField.Severity], GetFields(aside with { HighestSeverity = Severity.Info, ComponentNames = ["a"] }));
        Assert.Equal([RuleField.Conditions], GetFields(urgent));
        Assert.Equal([RuleField.Conditions], GetFields(urgent with { LowestSeverity = Severity.Low }));
        Assert.Equal([RuleField.Names], GetFields(aside with { ComponentNames = ["?*"] }));
        // The conditions of the other effect
        Assert.Equal([RuleField.Conditions], GetFields(aside with { ComponentNames = ["a"], LowestSeverity = Severity.Low }));
        Assert.Equal([RuleField.Conditions], GetFields(aside with { ComponentNames = ["a"], LikelihoodFromPercent = 1 }));
        Assert.Equal([RuleField.Conditions], GetFields(urgent with { ComponentNames = ["a"], HighestSeverity = Severity.Low }));
        Assert.Equal([RuleField.Conditions], GetFields(urgent with { ComponentNames = ["a"], LikelihoodBelowPercent = 1 }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10)]
    [InlineData(double.NaN)]
    public void ALikelihoodThatAsksNothingIsRefused(double percent)
    {
        Assert.Equal([RuleField.Likelihood], GetFields(new() { Effect = RuleEffect.SetAside, HighestSeverity = Severity.Low, LikelihoodBelowPercent = percent, IsEverywhere = true }));
        Assert.Equal([RuleField.Likelihood], GetFields(new() { Effect = RuleEffect.Urgent, LikelihoodFromPercent = percent, IsEverywhere = true }));
    }

    [Fact]
    public void EveryKindButABundleCanBeAProduct() =>
        Assert.Equal([BuildKind.Bundle], Enum.GetValues<BuildKind>().Where(x => GetFields(RuleJson.Read(Valid)! with { IsEverywhere = false, Products = [new() { Kind = x, Name = "web-01" }] }).Any()));

    [Fact]
    public void OneMoreThanEachMaximumIsRefused()
    {
        var scope = RuleJson.Read(Valid)!;
        Assert.Empty(GetFields(scope with { ComponentNames = Repeat("a", 50), ComponentTypes = Repeat("deb", 50) }));
        Assert.Equal([RuleField.Names], GetFields(scope with { ComponentNames = Repeat("a", 51) }));
        Assert.Equal([RuleField.Types], GetFields(scope with { ComponentTypes = Repeat("deb", 51) }));
        Assert.Empty(GetFields(scope with { ComponentNames = [new string('a', 200)] }));
        Assert.Equal([RuleField.Names], GetFields(scope with { ComponentNames = [new string('a', 201)] }));
        Assert.Empty(GetFields(scope with { IsEverywhere = false, Products = Products(200, 200) }));
        Assert.Equal([RuleField.Products], GetFields(scope with { IsEverywhere = false, Products = Products(201, 1) }));
        Assert.Equal([RuleField.Products], GetFields(scope with { IsEverywhere = false, Products = Products(1, 201) }));

        var request = new OwnRuleRequest { Name = new string('a', 200), Reason = new string('a', 2000), Scope = scope };
        Assert.Empty(RuleChecks.Find(request, _today, 10));
        Assert.Equal([RuleField.Name, RuleField.Reason], RuleChecks.Find(request with { Name = request.Name + "a", Reason = request.Reason + "a" }, _today, 10).Select(x => x.Field));

        static string[] Repeat(string text, int count) => [.. Enumerable.Repeat(text, count)];
        static ProductName[] Products(int count, int length) => [.. Enumerable.Repeat(new ProductName { Kind = BuildKind.Container, Name = new string('a', length) }, count)];
    }

    [Theory]
    [InlineData("a\0", false)]
    [InlineData("a\n", false)]
    [InlineData("a\ud800", false)]
    [InlineData(" ", false)]
    [InlineData("a 😀 è", true)]
    public void ANameHasOnlyCharactersThatCanBeKept(string name, bool expected)
    {
        var request = new OwnRuleRequest { Name = name, Reason = "x\ny", Scope = RuleJson.Read(Valid)! };

        Assert.Equal(expected, RuleChecks.Find(request, _today, 10).Count == 0);
    }

    [Fact]
    public void ADayThatIsOverIsRefusedOnlyWhenARuleIsSaved()
    {
        var scope = RuleJson.Read(Valid)! with { LastDay = _today.AddDays(-1) };

        Assert.Empty(RuleChecks.Find(scope, 10));
        Assert.Equal([RuleField.LastDay], RuleChecks.Find(new OwnRuleRequest { Name = "x", Reason = "x", Scope = scope }, _today, 10).Select(x => x.Field));
    }

    private static IEnumerable<RuleField> GetFields(RuleScope scope) => RuleChecks.Find(scope, 10).Select(x => x.Field);
}
