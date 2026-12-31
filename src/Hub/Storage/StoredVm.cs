namespace Yextly.Vardhall.Hub.Storage;

/// <summary>The last SBOM that was sent for a VM. It replaced the one before, so nothing else can say how that one was.</summary>
internal sealed class StoredVm
{
    /// <summary>In small letters.</summary>
    public required string Name { get; init; }

    /// <summary>When it was made, as it says itself. Dependency-Track keeps that too, but does not tell it.</summary>
    public required DateTimeOffset SbomCreatedAt { get; init; }

    /// <summary>How many different components it lists.</summary>
    public required int Components { get; init; }

    /// <summary>How many the last one had that was not much shorter than those before.</summary>
    public required int UsualComponents { get; init; }

    /// <summary>How many much shorter ones came since. With 0, this one is as usual.</summary>
    public required int ShortUploads { get; init; }
}
