namespace Yextly.Vardhall.Hub.Storage;

/// <summary>An application inside a container, as the upload of the container said it.</summary>
internal sealed class ContainerApplication
{
    public required Guid Id { get; init; }

    /// <summary>The repository, in small letters.</summary>
    public required string Container { get; init; }

    /// <summary>The tag.</summary>
    public required string Tag { get; init; }

    public required string Name { get; init; }

    public required string Version { get; init; }
}
