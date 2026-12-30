using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Environments;

internal sealed record ProjectChange
{
    public required HubProject Project { get; init; }

    /// <summary>All the environments that the tags of the build have to name.</summary>
    public required IReadOnlySet<string> Tags { get; init; }

    public required bool IsActive { get; init; }

    /// <summary>Whether somebody ended it.</summary>
    public required bool IsRetired { get; init; }

    /// <summary>Whether it is not checked any more after this.</summary>
    public bool Ends => Project.IsActive && !IsActive;

    public bool Returns => IsActive && !Project.IsActive;
}
