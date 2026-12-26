using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Yextly.Vardhall.Collector.Images;

namespace Yextly.Vardhall.Collector.Uploads;

/// <summary>An SBOM with the name and version it gets in the hub.</summary>
internal sealed partial record SbomUpload
{
    public required string Name { get; init; }

    public required string Version { get; init; }

    /// <summary>What the SBOM describes, such as "container" or "application".</summary>
    public required string Type { get; init; }

    public required int ComponentCount { get; init; }

    /// <summary>The newest build of its name. The hub keeps checking it even when nobody uses it.</summary>
    public required bool IsLatest { get; init; }

    /// <summary>The version line it belongs to, such as "1.4". The hub keeps checking the newest build of each line.</summary>
    public string? Line { get; init; }

    /// <summary>Only for a bundle: the containers for which it lists no application.</summary>
    public required IReadOnlyList<string> ContainersWithoutApplications { get; init; }

    public required ReadOnlyMemory<byte> Content { get; init; }

    public override string ToString() => $"{Name}:{Version}";

    /// <summary>Refuses what the hub would store, but show as safe or never match with an environment.</summary>
    public static SbomUpload Create(byte[] content, string name, string version, bool isLatest, string? line)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(version);

        var bom = ImageBomCompleter.Read(content);
        var (type, count) = Describe(bom);
        name = name.Trim();
        version = version.Trim();

        if ((name.Length == 0) || (version.Length == 0))
        {
            throw new CollectionException("The name and the version cannot be empty.");
        }

        line = line?.Trim();
        if ((line != null) && !LineName().IsMatch(line))
        {
            throw new CollectionException("The version line can only have letters, digits, dots, underscores and hyphens, such as 1.4.");
        }

        IReadOnlyList<string> withoutApplications = [];
        if (type == "platform")
        {
            withoutApplications = BundleFile.IsBundle(bom)
                ? BundleFile.Check(bom)
                : throw new CollectionException($"This SBOM describes an environment, or it is a bundle without the property {BundleFile.MarkProperty}. Environments are used with \"vardhall mark\".");
        }

        if (type == "container")
        {
            // Registries only have lower case names. With two spellings the hub would have two containers, each with its own latest build
#pragma warning disable CA1308
            name = name.ToLowerInvariant();
#pragma warning restore CA1308

            CheckContainer(name, version);
        }

        return new SbomUpload { Name = name, Version = version, Type = type, ComponentCount = count, IsLatest = isLatest, Line = line, ContainersWithoutApplications = withoutApplications, Content = content };
    }

    /// <summary>A container under any other name never matches with an environment.</summary>
    /// <param name="name">The repository, in lower case.</param>
    /// <param name="version">The tag.</param>
    public static void CheckContainer(string name, string version)
    {
        if (!RepositoryName().IsMatch(name))
        {
            throw new CollectionException($"The name of a container has to be its repository with the registry and without the tag, such as registry.example.com/web/shop. It is \"{name}\".");
        }

        if (!TagName().IsMatch(version))
        {
            throw new CollectionException($"The version of a container has to be its tag, such as 1.4.0. It is \"{version}\".");
        }
    }

    private static (string Type, int Count) Describe(JsonObject bom)
    {
        try
        {
            var type = bom["metadata"]?["component"]?["type"]?.GetValue<string>();
            var count = (bom["components"] as JsonArray)?.Count ?? 0;

            return string.IsNullOrWhiteSpace(type) ? throw new CollectionException("The SBOM does not say what it describes, in metadata.component.type.")
                : count == 0 ? throw new CollectionException("The SBOM lists no component. The hub would show it as safe.")
                : (type, count);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new CollectionException($"The SBOM is not valid CycloneDX: {ex.Message}", ex);
        }
    }

    // The first part is a registry only with a dot, a port, or as localhost. Otherwise it is a folder of Docker Hub
    [GeneratedRegex(@"\A(localhost|[a-z0-9-]+(\.[a-z0-9-]+)+|[a-z0-9-]+(?=:))(:[0-9]+)?(/[a-z0-9]+([._-]+[a-z0-9]+)*)+\z", RegexOptions.CultureInvariant)]
    private static partial Regex RepositoryName();

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9._-]{0,127}\z", RegexOptions.CultureInvariant)]
    private static partial Regex TagName();

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,99}\z", RegexOptions.CultureInvariant)]
    private static partial Regex LineName();
}
