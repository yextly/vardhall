namespace Yextly.Vardhall.Collector.DotNet;

internal sealed record SharedFramework
{
    public required string Name { get; init; }

    public required string MinimumVersion { get; init; }
}
