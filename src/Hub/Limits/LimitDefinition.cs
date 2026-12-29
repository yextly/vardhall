using System.Globalization;
using System.Text.Json;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Limits;

/// <summary>Which values a limit can have.</summary>
internal sealed record LimitDefinition
{
    public required string Name { get; init; }

    public required LimitUnit Unit { get; init; }

    public required decimal Default { get; init; }

    public required decimal Minimum { get; init; }

    public required decimal Maximum { get; init; }

    public bool IsLowerLessStrict { get; init; }

    /// <summary>Two at most, as the database keeps them. Without them, only whole numbers are accepted.</summary>
    public bool HasDecimals { get; init; }

    public bool Accepts(decimal value) => (value >= Minimum) && (value <= Maximum) && decimal.IsInteger(HasDecimals ? value * 100 : value);

    /// <returns>Null when it is no number, or none that is accepted.</returns>
    public decimal? Read(JsonElement value) => (value.ValueKind == JsonValueKind.Number) && value.TryGetDecimal(out var number) && Accepts(number) ? number : null;

    /// <summary>What to tell somebody who sent another value.</summary>
    public string DescribeRange() => $"{Name} has to be a {(HasDecimals ? "number" : "whole number")} from {Write(Minimum)} to {Write(Maximum)}{(HasDecimals ? ", with two decimals at most" : "")}.";

    /// <summary>For the audit log.</summary>
    public string Describe(decimal value) => value == Default ? $"{Write(value)} (default)" : Accepts(value) ? Write(value) : $"{Write(value)} (not used, because it is not accepted)";

    /// <summary>The database keeps zeros at the end, and the same value has to look the same.</summary>
    public static string Write(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
