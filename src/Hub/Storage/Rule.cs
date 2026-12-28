using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Storage;

/// <summary>What somebody chose for a rule. One without a row is off.</summary>
internal sealed class Rule
{
    public required RuleKind Kind { get; init; }

    public required CheckMode Mode { get; set; }

    public required string ChangedBy { get; set; }

    public required DateTimeOffset ChangedAt { get; set; }
}
