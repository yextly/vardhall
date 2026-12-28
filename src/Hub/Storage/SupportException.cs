using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Storage;

/// <summary>Why a release line without support has to stay somewhere, and until when. It is never changed or deleted, so the history stays.</summary>
internal sealed class SupportException
{
    public const int MaximumText = 1000;
    public const int MaximumName = 200;

    public required Guid Id { get; init; }

    public required string Product { get; init; }

    public required string Line { get; init; }

    public required string Name { get; init; }

    /// <summary>Empty when it counts everywhere.</summary>
    public required List<string> Environments { get; init; }

    public required bool IsEverywhere { get; init; }

    public required ExceptionCause Cause { get; init; }

    public string? Reference { get; init; }

    public required string Responsible { get; init; }

    public required string Measures { get; init; }

    public required DateOnly RequiredUntil { get; init; }

    public required DateOnly ReviewOn { get; init; }

    public string? Note { get; init; }

    public required string MadeBy { get; init; }

    public required DateTimeOffset MadeAt { get; init; }

    public string? EndedBy { get; set; }

    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>The one that a review made of it.</summary>
    public Guid? ReplacedBy { get; set; }
}
