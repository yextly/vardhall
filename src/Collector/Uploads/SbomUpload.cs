using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Yextly.Vardhall.Collector.Clusters;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Images;

namespace Yextly.Vardhall.Collector.Uploads;

/// <summary>An SBOM with the name and version it gets in the hub.</summary>
internal sealed partial record SbomUpload
{
    /// <summary>The type of a container.</summary>
    public const string Container = "container";
    public const string Bundle = "platform";
    public const string Cluster = "cluster";

    /// <summary>As much as Dependency-Track 5.2.3 accepts without a setting of its own.</summary>
    public const int MaximumSize = 100 * 1024 * 1024;

    /// <summary>Of all the paths of the applications of a container. They are part of the address, and a server accepts about 8 KB there.</summary>
    public const int MaximumContent = 6000;

    /// <summary>Of everything in the JSON. A real SBOM of the maximum size has fewer, and each one needs memory.</summary>
    public const int MaximumEntries = 10_000_000;

    public static string TooLarge { get; } = $"The SBOM is larger than {MaximumSize / 1024 / 1024} MB.";

    public required string Name { get; init; }

    public required string Version { get; init; }

    /// <summary>What the SBOM describes, such as "container", "application" or "cluster".</summary>
    public required string Type { get; init; }

    public required int ComponentCount { get; init; }

    /// <summary>The newest build of its name. The hub keeps checking it even when nobody uses it.</summary>
    public required bool IsLatest { get; init; }

    /// <summary>The version line it belongs to, such as "1.4". The hub keeps checking the newest build of each line.</summary>
    public string? Line { get; init; }

    /// <summary>For a bundle, what it says about each container. For a container, what was said about it with the upload, or nothing.</summary>
    public required IReadOnlyList<ContainerContent> Contents { get; init; }

    /// <summary>Only for a bundle: the containers for which it lists no application.</summary>
    public IEnumerable<string> ContainersWithoutApplications => Contents.Where(x => x.Applications.Count == 0).Select(x => x.Container.ToString());

    public required ReadOnlyMemory<byte> Content { get; init; }

    public override string ToString() => $"{Name}:{Version}";

    public byte[] Compress()
    {
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(Content.Span);
        }

        return compressed.ToArray();
    }

    /// <summary>Refuses what the hub would store, but show as safe or never match with an environment.</summary>
    /// <param name="content">The file.</param>
    /// <param name="name">The name in the hub.</param>
    /// <param name="version">The version in the hub.</param>
    /// <param name="isLatest">Whether this is the newest build of that name.</param>
    /// <param name="line">The version line of the build. Null for none.</param>
    /// <param name="applications">The paths of the applications inside a container. None when nothing is said about them.</param>
    public static SbomUpload Create(byte[] content, string name, string version, bool isLatest, string? line, IReadOnlyList<string>? applications = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(version);

        if (content.Length > MaximumSize)
        {
            throw new CollectionException(TooLarge);
        }

        CheckEntries(content);
        var bom = ImageBomCompleter.Read(content);
        var (type, count) = Describe(bom);
        name = name.Trim();
        version = version.Trim();

        if ((name.Length == 0) || (version.Length == 0))
        {
            throw new CollectionException("The name and the version cannot be empty.");
        }

        // Dependency-Track removes some of them, and then it is the name of another build
        if (name.Any(char.IsControl) || version.Any(char.IsControl))
        {
            throw new CollectionException("The name and the version cannot have control characters.");
        }

        line = line?.Trim();
        if ((line != null) && !LineName().IsMatch(line))
        {
            throw new CollectionException("The version line can only have letters, digits, dots, underscores and hyphens, such as 1.4.");
        }

        IReadOnlyList<ContainerContent> contents = [];
        if ((type == Bundle) && ClusterBomCompleter.IsCluster(bom))
        {
            ClusterBomCompleter.CheckNames(bom);
            type = Cluster;
        }

        if (type == Bundle)
        {
            contents = BundleFile.IsBundle(bom)
                ? BundleFile.Check(bom)
                : throw new CollectionException($"This SBOM describes an environment, or it is a bundle without the property {BundleFile.MarkProperty}. Environments are used with \"vardhall link --from\".");
        }

        if (type == Container)
        {
            // Registries only have lower case names. With two spellings the hub would have two containers, each with its own latest build
#pragma warning disable CA1308
            name = name.ToLowerInvariant();
#pragma warning restore CA1308

            CheckContainer(name, version);
        }

        if (applications is { Count: > 0 })
        {
            contents = type == Container
                ? [new ContainerContent(new ContainerReference { Name = name, Version = version }, ReadApplications(applications))]
                : throw new CollectionException($"Only the SBOM of a container can say which applications are inside, and this one describes: {Show(type)}.{(type == Bundle ? " A bundle lists them in its file." : "")}");
        }

        return new SbomUpload { Name = name, Version = version, Type = type, ComponentCount = count, IsLatest = isLatest, Line = line, Contents = contents, Content = content };
    }

    /// <summary>A container under any other name never matches with an environment.</summary>
    /// <param name="name">The repository, in lower case.</param>
    /// <param name="version">The tag.</param>
    public static void CheckContainer(string name, string version)
    {
        if (!RepositoryName().IsMatch(name))
        {
            throw new CollectionException($"The name of a container has to be its repository with the registry and without the tag, such as registry.example.com/web/shop. It is \"{Show(name)}\".");
        }

        if (!TagName().IsMatch(version))
        {
            throw new CollectionException($"The version of a container has to be its tag, such as 1.4.0. It is \"{Show(version)}\".");
        }
    }

    /// <summary>A part of the file as a message can have it. A terminal would obey the control characters.</summary>
    public static string Show(string text) => string.Concat(text.Select(x => char.IsControl(x) ? '?' : x));

    private static HashSet<ApplicationReference> ReadApplications(IReadOnlyList<string> paths)
    {
        if (paths.Sum(x => Uri.EscapeDataString(x).Length + "&contains=".Length) > MaximumContent)
        {
            throw new CollectionException($"The paths of the applications are too long for one address. List them in a bundle instead.");
        }

        var found = new Dictionary<(string Name, string? Version), ApplicationReference>();
        foreach (var path in paths.Select(ItemPath.Parse))
        {
            if ((path.Kind != ItemKind.Application) || path.Version is not { } version)
            {
                throw new CollectionException($"{path} is not one application. A correct path is applications/shop-cart/3.1.0.");
            }

            // As its own upload would refuse or change it. It would never match
            if (path.Name.Any(char.IsControl) || version.Any(char.IsControl) || (path.Name.Trim() != path.Name) || (version.Trim() != version))
            {
                throw new CollectionException($"{path} cannot have control characters, or start or end with a space.");
            }

            found.TryAdd(BundleLinks.GetKey(path.Name, version), new ApplicationReference { Name = path.Name, Version = version });
        }

        return [.. found.Values];
    }

    // Before the content becomes objects, because a small file can become gigabytes of them
    private static void CheckEntries(ReadOnlySpan<byte> json)
    {
        json = json.StartsWith("\uFEFF"u8) ? json[3..] : json;
        var reader = new Utf8JsonReader(json);
        var (entries, isInComponents) = (0, false);
        try
        {
            while (reader.Read())
            {
                if (++entries > MaximumEntries)
                {
                    throw new CollectionException($"The SBOM has more than {MaximumEntries} entries.");
                }

                if (reader.CurrentDepth == 1)
                {
                    isInComponents = reader.TokenType == JsonTokenType.PropertyName ? reader.ValueTextEquals("components"u8) : isInComponents && (reader.TokenType == JsonTokenType.StartArray);
                }
                else if (isInComponents && (reader.CurrentDepth == 2) && (reader.TokenType is not (JsonTokenType.StartObject or JsonTokenType.EndObject)))
                {
                    throw new CollectionException("The SBOM is not valid CycloneDX: a component is not an object.");
                }
            }
        }
        catch (JsonException ex)
        {
            throw new CollectionException($"The SBOM cannot be read: {Show(ex.Message)}", ex);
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
            throw new CollectionException($"The SBOM is not valid CycloneDX: {Show(ex.Message)}", ex);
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
