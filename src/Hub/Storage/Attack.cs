namespace Yextly.Vardhall.Hub.Storage;

/// <summary>A vulnerability that attackers used. The sources can forget it, and then a rule would set it aside.</summary>
internal sealed class Attack
{
    /// <summary>Longer than any real one.</summary>
    public const int MaximumNumber = 200;

    /// <summary>Its CVE number, or another number when it has none.</summary>
    public required string Number { get; init; }

    public required DateTimeOffset SeenAt { get; init; }
}
