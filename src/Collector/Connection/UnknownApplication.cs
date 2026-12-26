namespace Yextly.Vardhall.Collector.Connection;

internal sealed record UnknownApplication
{
    public required string Application { get; init; }

    public required string Container { get; init; }
}
