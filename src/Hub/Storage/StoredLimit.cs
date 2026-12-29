namespace Yextly.Vardhall.Hub.Storage;

/// <summary>A limit that somebody changed. One without a row has its default.</summary>
internal sealed class StoredLimit
{
    public required string Name { get; init; }

    public required decimal Value { get; set; }

    public required string ChangedBy { get; set; }

    public required DateTimeOffset ChangedAt { get; set; }
}
