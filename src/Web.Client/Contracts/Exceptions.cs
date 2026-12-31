namespace Yextly.Vardhall.Web.Client.Contracts;

/// <summary>Why something without support has to stay.</summary>
public enum ExceptionCause
{
    /// <summary>A contract or a law requires it.</summary>
    Obligation,
    NoReplacement,

    /// <summary>The customer has not agreed to the update yet.</summary>
    UpdateNotAgreed,

    /// <summary>Somebody pays for fixes after the end.</summary>
    ExtendedSupport,
}

public enum ExceptionState
{
    Active,

    /// <summary>Its last day has passed, so everything is open again.</summary>
    Ended,
    Withdrawn,

    /// <summary>A review replaced it with a newer one.</summary>
    Reviewed,
}

/// <param name="Product">The id of the product.</param>
/// <param name="Line">Its release line. All versions of it are included.</param>
/// <param name="Environments">Where it counts. Empty when it counts everywhere.</param>
/// <param name="IsEverywhere">Also in the newest builds and in environments that come later.</param>
/// <param name="Cause">Why it has to stay.</param>
/// <param name="Reference">Such as the number of a contract. Everybody who reads the pages sees it.</param>
/// <param name="Responsible">The person who answers for it.</param>
/// <param name="Measures">What reduces the risk.</param>
/// <param name="RequiredUntil">The last day on which it is needed, in UTC.</param>
/// <param name="ReviewOn">The last day before somebody has to look at it again, in UTC.</param>
public sealed record ExceptionRequest(string? Product, string? Line, IReadOnlyList<string>? Environments, bool IsEverywhere, ExceptionCause Cause, string? Reference, string? Responsible, string? Measures, DateOnly? RequiredUntil, DateOnly? ReviewOn);

/// <param name="Note">What the review found.</param>
/// <param name="ReviewOn">The last day before the next one, in UTC.</param>
public sealed record ExceptionReview(string? Note, DateOnly? ReviewOn);

public sealed record ExceptionInfo
{
    public required Guid Id { get; init; }

    public required string Product { get; init; }

    public required string Line { get; init; }

    /// <summary>The product with its line, as it was called then.</summary>
    public required string Name { get; init; }

    /// <summary>Empty when it counts everywhere.</summary>
    public required IReadOnlyList<string> Environments { get; init; }

    public required bool IsEverywhere { get; init; }

    public required ExceptionCause Cause { get; init; }

    public string? Reference { get; init; }

    public required string Responsible { get; init; }

    public required string Measures { get; init; }

    public required DateOnly RequiredUntil { get; init; }

    public required DateOnly ReviewOn { get; init; }

    /// <summary>What the last review found. Null before the first one.</summary>
    public string? Note { get; init; }

    public required ExceptionState State { get; init; }

    /// <summary>Whether something it counts for still runs the product. Null when that is not known.</summary>
    public bool? IsNeeded { get; init; }

    /// <summary>What it names runs the product, but it counts nowhere, because an environment without an exception has the VM too.</summary>
    public bool IsWithoutEffect { get; init; }

    /// <summary>Whether a build still has the release line. Without one it has no page.</summary>
    public bool HasPage { get; init; }

    public required string MadeBy { get; init; }

    public required DateTimeOffset MadeAt { get; init; }

    public string? EndedBy { get; init; }

    public DateTimeOffset? EndedAt { get; init; }
}

/// <summary>An exception that covers a vulnerability.</summary>
/// <param name="Product">The id of the product.</param>
/// <param name="Line">Its release line.</param>
/// <param name="Name">The product with its line.</param>
/// <param name="Cause">Why it has to stay.</param>
/// <param name="LastDay">Later the vulnerability is open again.</param>
public sealed record ExceptionCover(string Product, string Line, string Name, ExceptionCause Cause, DateOnly LastDay);

/// <param name="Cause">Why it has to stay.</param>
/// <param name="LastDay">The first day on which one of its exceptions ends.</param>
public sealed record ExceptionMark(ExceptionCause Cause, DateOnly LastDay);
