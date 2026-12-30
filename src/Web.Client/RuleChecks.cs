using System.Globalization;
using System.Text;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Web.Client;

public enum RuleField
{
    Name,
    Reason,
    Severity,
    Likelihood,
    Types,
    Names,
    Conditions,
    Products,
    LastDay,
}

/// <param name="Field">Where the sentence belongs in the form.</param>
/// <param name="Reason">Why it is refused.</param>
public sealed record RuleProblem(RuleField Field, string Reason);

/// <summary>What a rule may say. The form, the host and the reader of the stored rules use the same checks.</summary>
public static class RuleChecks
{
    public const int MaximumRules = 200;
    public const int MaximumName = 200;
    public const int MaximumReason = 2_000;
    public const int MaximumItems = 50;
    public const int MaximumProducts = 200;

    /// <summary>An instance cannot call only something more likely than this urgent, in percent.</summary>
    public const int HighestUrgentPercent = 20;

    /// <summary>Everything that is wrong with what somebody wants to save.</summary>
    /// <param name="request">The rule.</param>
    /// <param name="today">In UTC.</param>
    /// <param name="urgentPercent">What is at least this likely is always urgent.</param>
    public static IReadOnlyList<RuleProblem> Find(OwnRuleRequest request, DateOnly today, decimal urgentPercent)
    {
        ArgumentNullException.ThrowIfNull(request);

        List<RuleProblem> problems = [];
        AddText(RuleField.Name, "The name", request.Name, MaximumName, allowsLines: false);
        AddText(RuleField.Reason, "The reason", request.Reason, MaximumReason, allowsLines: true);
        problems.AddRange(Find(request.Scope, today, urgentPercent));
        return problems;

        void AddText(RuleField field, string title, string text, int maximum, bool allowsLines)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                problems.Add(new(field, $"{title} is missing."));
            }
            else if (text.Length > maximum)
            {
                problems.Add(new(field, $"{title} is longer than {Text.Number(maximum)} characters."));
            }
            else if (IsStrange(text, allowsLines))
            {
                problems.Add(new(field, $"{title} has a character that cannot be kept."));
            }
        }
    }

    /// <summary>What is wrong with what somebody wants the rule to do from now on.</summary>
    public static IReadOnlyList<RuleProblem> Find(RuleScope scope, DateOnly today, decimal urgentPercent) =>
        [.. Find(scope, urgentPercent), .. scope?.LastDay < today ? [new RuleProblem(RuleField.LastDay, "The last day is over. Days end in UTC.")] : Array.Empty<RuleProblem>()];

    /// <summary>What is wrong with what the rule does. A stored rule with a problem matches nothing.</summary>
    /// <param name="scope">What it does.</param>
    /// <param name="urgentPercent">The highest value for a stored rule, because a rule must not break when somebody lowers the limit. What is urgent stays open anyway.</param>
    public static IReadOnlyList<RuleProblem> Find(RuleScope scope, decimal urgentPercent)
    {
        ArgumentNullException.ThrowIfNull(scope);

        List<RuleProblem> problems = [];
        switch (scope.Effect)
        {
            case RuleEffect.SetAside:
                AddSetAside();
                break;
            case RuleEffect.Urgent:
                AddUrgent();
                break;
            default:
                problems.Add(new(RuleField.Conditions, "The rule has to set aside or mark as urgent."));
                break;
        }

        if ((scope.LikelihoodBelowPercent ?? scope.LikelihoodFromPercent) is { } percent && !((percent > 0) && (percent < (double)urgentPercent)))
        {
            problems.Add(new(RuleField.Likelihood, $"The likelihood has to be above 0 % and less than {Text.LimitValue(urgentPercent)} %. From {Text.LimitValue(urgentPercent)} % on, everything is urgent already."));
        }

        AddItems(RuleField.Types, "kinds", scope.ComponentTypes, x => x.All(c => char.IsAsciiLetterOrDigit(c) || (c is '.' or '+' or '-')), "A kind of component has only letters, digits, dots, plus signs and hyphens, such as deb or nuget.");
        AddItems(RuleField.Names, "names", scope.ComponentNames, _ => true, "");
        AddProducts();
        return problems;

        void AddSetAside()
        {
            if ((scope.LowestSeverity != null) || (scope.LikelihoodFromPercent != null))
            {
                problems.Add(new(RuleField.Conditions, "\"At least\" is only for a rule that marks as urgent."));
            }

            if (!IsChoice(scope.HighestSeverity))
            {
                problems.Add(new(RuleField.Severity, "Choose the highest severity that it may set aside."));
            }

            if ((scope.LikelihoodBelowPercent == null) && (scope.ComponentTypes == null) && (scope.ComponentNames == null))
            {
                problems.Add(new(RuleField.Conditions, "Say more than the severity: a likelihood, a kind or a name of the component."));
            }
        }

        void AddUrgent()
        {
            if ((scope.HighestSeverity != null) || (scope.LikelihoodBelowPercent != null))
            {
                problems.Add(new(RuleField.Conditions, "\"At most\" is only for a rule that sets aside."));
            }

            if ((scope.LowestSeverity != null) && !IsChoice(scope.LowestSeverity))
            {
                problems.Add(new(RuleField.Severity, "Choose low, medium, high or critical."));
            }

            // "At least low" alone would ask nearly nothing
            if ((scope.LowestSeverity is null or Severity.Low) && (scope.LikelihoodFromPercent == null) && (scope.ComponentTypes == null) && (scope.ComponentNames == null))
            {
                problems.Add(new(RuleField.Conditions, "Say more: a severity of at least medium, a likelihood, a kind or a name of the component."));
            }
        }

        void AddItems(RuleField field, string title, IReadOnlyList<string>? items, Func<string, bool> isValid, string reason)
        {
            if (items == null)
            {
                return;
            }

            if (items.Count is 0 or > MaximumItems)
            {
                problems.Add(new(field, $"Write 1 to {MaximumItems} {title}, or none at all."));
            }
            else if (items.FirstOrDefault(x => x is not { Length: > 0 and <= MaximumName } || IsStrange(x, allowsLines: false) || (x != x.Trim())) is { } || items.Any(x => x is null))
            {
                problems.Add(new(field, $"One of the {title} is empty, has a space around it, has a strange character, or is longer than {MaximumName} characters."));
            }
            // It would match nearly everything, so it asks nothing
            else if (items.FirstOrDefault(x => !x.Any(char.IsLetterOrDigit)) is { } empty)
            {
                problems.Add(new(field, $"\"{empty}\" needs at least one letter or digit."));
            }
            else if (!items.All(isValid))
            {
                problems.Add(new(field, reason));
            }
        }

        void AddProducts()
        {
            if (scope.IsEverywhere == (scope.Products != null))
            {
                problems.Add(new(RuleField.Products, "Choose either everywhere or some products."));
            }
            else if (scope.Products is { } products)
            {
                if (products.Count is 0 or > MaximumProducts)
                {
                    problems.Add(new(RuleField.Products, $"Choose 1 to {MaximumProducts} products."));
                }
                else if (products.Any(x => x is not { Kind: BuildKind.Application or BuildKind.Container or BuildKind.Cluster or BuildKind.Vm, Name.Length: <= MaximumName } || string.IsNullOrWhiteSpace(x.Name) || IsStrange(x.Name, allowsLines: false)))
                {
                    problems.Add(new(RuleField.Products, "One of the products is no application, container, cluster or VM, or its name cannot be kept."));
                }
            }
        }
    }

    /// <summary>The number that people see. A cast keeps the digits behind it, so 0.7 would be a bit less.</summary>
    public static decimal ToDecimal(double value) => decimal.Parse(value.ToString(CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);

    private static bool IsChoice(Severity? severity) => severity is Severity.Low or Severity.Medium or Severity.High or Severity.Critical;

    // The database does not take each of them, and nobody would see the others. Half of a pair is read as the replacement character
    private static bool IsStrange(string text, bool allowsLines) =>
        text.EnumerateRunes().Any(x => (x == Rune.ReplacementChar) || (Rune.IsControl(x) && !(allowsLines && (x.Value is '\n' or '\r' or '\t'))));
}
