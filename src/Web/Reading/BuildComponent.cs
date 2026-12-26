namespace Yextly.Vardhall.Web.Reading;

/// <summary>A component as the SBOM of a build lists it.</summary>
/// <param name="Name">Its name and version.</param>
/// <param name="IsIdentified">False when nothing says which package it is.</param>
/// <param name="IsFile">A single file. The hub looks for no vulnerabilities in it.</param>
internal sealed record BuildComponent(ComponentName Name, bool IsIdentified, bool IsFile);
