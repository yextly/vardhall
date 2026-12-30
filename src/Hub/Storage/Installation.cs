namespace Yextly.Vardhall.Hub.Storage;

/// <summary>There is one when the database was set up, so the first administrator is never created twice.</summary>
internal sealed class Installation
{
    public const int OnlyId = 1;

    public int Id { get; init; } = OnlyId;

    public required DateTimeOffset CompletedAt { get; init; }

    /// <summary>When the tags that say where a build is in use became links. After that, nothing reads them any more. Null before.</summary>
    public DateTimeOffset? LinksTakenOverAt { get; set; }
}
