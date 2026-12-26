namespace Yextly.Vardhall.Web.Storage;

/// <summary>There is one when the database was set up, so the first administrator is never created twice.</summary>
internal sealed class Installation
{
    public const int OnlyId = 1;

    public int Id { get; init; } = OnlyId;

    public required DateTimeOffset CompletedAt { get; init; }
}
