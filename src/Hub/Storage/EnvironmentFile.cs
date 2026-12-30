namespace Yextly.Vardhall.Hub.Storage;

/// <summary>From when the data of an environment are, as the version before the links kept it. It is only read, once.</summary>
internal sealed class EnvironmentFile
{
    /// <summary>In small letters, as in the tags of the builds.</summary>
    public required string Environment { get; init; }

    /// <summary>What the last trusted file itself says, not when it came. An older one is not trusted after it.</summary>
    public required DateTimeOffset Timestamp { get; set; }

    /// <summary>From when everything is that the hub shows for it, with what its cluster shares. Null when that is not known.</summary>
    public DateTimeOffset? DataFrom { get; set; }

    /// <summary>When that was kept. Builds that were read before do not show it yet.</summary>
    public required DateTimeOffset SavedAt { get; set; }
}
