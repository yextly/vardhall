namespace Yextly.Vardhall.Collector.Environments;

/// <summary>An application as a bundle lists it, with the name and version of its SBOM.</summary>
internal sealed record ApplicationReference
{
    public required string Name { get; init; }

    public required string Version { get; init; }

    public override string ToString() => $"{Name}:{Version}";
}
