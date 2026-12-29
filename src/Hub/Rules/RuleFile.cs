using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>What a file with rules says. The export writes the same.</summary>
internal sealed record RuleFile
{
    public const int CurrentFormat = 1;

    /// <summary>Another number is refused, because it can mean something else.</summary>
    public required int Format { get; init; }

    public required IReadOnlyList<RuleInFile> Rules { get; init; }
}

/// <summary>One rule, with the same fields as in the audit log.</summary>
internal sealed record RuleInFile
{
    public required string Name { get; init; }

    public required string Reason { get; init; }

    /// <summary>Null when the file does not say it. Then it only counts.</summary>
    public CheckMode? Mode { get; init; }

    public required RuleScope Rule { get; init; }
}
