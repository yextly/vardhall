namespace Yextly.Vardhall.Collector.DependencyTrack;

/// <summary>A component that a policy of the recommended settings reports as not checked.</summary>
/// <param name="Project">The build that contains it.</param>
/// <param name="Component">The component.</param>
/// <param name="IsIdentified">False when nothing says which package it is.</param>
internal sealed record UncheckedComponent(Guid Project, ComponentName Component, bool IsIdentified);
