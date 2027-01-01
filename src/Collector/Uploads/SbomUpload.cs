using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Yextly.Vardhall.Collector.Clusters;
using Yextly.Vardhall.Collector.Connection;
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
    public const string Vm = "vm";

    /// <summary>Dependency-Track has an entry for each version, and a VM only one. Nothing else can have this version, so an entry without an SBOM is known to be a VM too.</summary>
    public const string VmVersion = "(vm)";

    // The type of a VM in an SBOM. Syft writes the other one for a server and for any folder
    private const string Device = "device";
    private const string File = "file";

    /// <summary>As much as Dependency-Track 5.2.3 accepts without a setting of its own.</summary>
    public const int MaximumSize = 100 * 1024 * 1024;

    /// <summary>Of all the paths of the applications of a container. They are part of the address, and a server accepts about 8 KB there.</summary>
    public const int MaximumContent = 6000;

    /// <summary>Of everything in the JSON. A real SBOM of the maximum size has fewer, and each one needs memory.</summary>
    public const int MaximumEntries = 10_000_000;

    private static readonly string[] _systemPackages = ["pkg:deb/", "pkg:rpm/", "pkg:apk/", "pkg:alpm/"];

    public static string TooLarge { get; } = $"The SBOM is larger than {MaximumSize / 1024 / 1024} MB.";

    public required string Name { get; init; }

    /// <summary>Empty for a VM, which has none.</summary>
    public required string Version { get; init; }

    /// <summary>What the SBOM describes, such as "container", "application", "cluster" or "vm".</summary>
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

    /// <summary>When the SBOM was made, as it says itself. Only for a VM, where an older one must not replace a newer one.</summary>
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>For a VM, how many it lists as the pages count them: each one once, and no files.</summary>
    public int DifferentComponents { get; init; }

    public required ReadOnlyMemory<byte> Content { get; init; }

    /// <summary>What was added to the content. Null when nobody asked for it.</summary>
    public SbomEnrichment? Enrichment { get; init; }

    public override string ToString() => Type == Vm ? Name : $"{Name}:{Version}";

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
    /// <param name="version">The version in the hub. None for a VM.</param>
    /// <param name="isLatest">Whether this is the newest build of that name.</param>
    /// <param name="line">The version line of the build. Null for none.</param>
    /// <param name="applications">The paths of the applications inside a container. None when nothing is said about them.</param>
    /// <param name="isVm">Whether the sender says that it is about a VM. The SBOM can say it too.</param>
    /// <param name="addsNames">Whether the missing names are added. Only the sender does it, and what receives an SBOM stores it as it came.</param>
    public static SbomUpload Create(byte[] content, string name, string? version, bool isLatest, string? line, IReadOnlyList<string>? applications = null, bool isVm = false, bool addsNames = false)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(name);

        if (content.Length > MaximumSize)
        {
            throw new CollectionException(TooLarge);
        }

        CheckEntries(content, "The SBOM");
        var bom = ImageBomEnricher.Read(content);
        var (type, count) = Describe(bom);
        SbomEnrichment? enrichment = null;
        if (addsNames)
        {
            enrichment = SbomEnrichment.Apply(bom);
            if (enrichment.CanHaveChanged)
            {
                content = WriteWithNames(bom);
                (type, count) = Describe(bom);
            }
        }

        name = name.Trim();
        version = version?.Trim() ?? "";

        if (isVm || (type == Device))
        {
            return CreateVm(bom, type, name, version, isLatest || (line != null), applications, count, content) with { Enrichment = enrichment };
        }

        if ((name.Length > 0) && (version.Length == 0))
        {
            throw new CollectionException("Only a VM has no version. Add --version.");
        }

        if (version == VmVersion)
        {
            throw new CollectionException($"The version {VmVersion} is only for VMs. Use another one.");
        }

        if (name.Length == 0)
        {
            throw new CollectionException("The name cannot be empty.");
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
        if ((type == Bundle) && ClusterBomEnricher.IsCluster(bom))
        {
            ClusterBomEnricher.CheckNames(bom);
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

        return new SbomUpload { Name = name, Version = version, Type = type, ComponentCount = count, IsLatest = isLatest, Line = line, Contents = contents, Content = content, Enrichment = enrichment };
    }

    // The hub has the same limits, and its message would be about a file that nobody has
    private static byte[] WriteWithNames(JsonObject bom)
    {
        var content = ImageBomEnricher.Write(bom, isIndented: false);
        if (content.Length > MaximumSize)
        {
            throw new CollectionException($"With the missing names added, the SBOM is larger than {MaximumSize / 1024 / 1024} MB.");
        }

        CheckEntries(content, "With the missing names added, the SBOM");
        return content;
    }

    private static SbomUpload CreateVm(JsonObject bom, string type, string name, string version, bool hasMark, IReadOnlyList<string>? applications, int count, byte[] content)
    {
        if (type is not (Device or File))
        {
            throw new CollectionException($"The SBOM says that it describes: {Show(type)}. Only the SBOM of a whole machine can be uploaded as a VM.");
        }

        if ((version.Length > 0) || hasMark)
        {
            throw new CollectionException("A VM has no version, no version line and no latest build, because each upload replaces the one before. Leave them out.");
        }

        if (applications is { Count: > 0 })
        {
            throw new CollectionException("Only the SBOM of a container can say which applications are inside, and this one describes a VM.");
        }

        if (name.Length is 0 or > LinkRequest.MaximumPlaceName)
        {
            throw new CollectionException($"The name of a VM needs 1 to {LinkRequest.MaximumPlaceName} characters.");
        }

        if (name.Any(char.IsControl))
        {
            throw new CollectionException("The name cannot have control characters.");
        }

        try
        {
            CheckSystem(bom);
            if (!DateTimeOffset.TryParse(bom["metadata"]!["timestamp"]?.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var createdAt))
            {
                throw new CollectionException("The SBOM does not say when it was made, in metadata.timestamp. An older one could replace a newer one.");
            }

            return new SbomUpload
            {
                // Two spellings are the same server, and would be two entries
#pragma warning disable CA1308
                Name = name.ToLowerInvariant(),
#pragma warning restore CA1308
                Version = "",
                Type = Vm,
                ComponentCount = count,
                IsLatest = false,
                Contents = [],
                CreatedAt = createdAt,
                DifferentComponents = ImageBomEnricher.Flatten(bom["components"]!.AsArray())
                    .Where(x => x["type"]?.GetValue<string>() != File)
                    .DistinctBy(x => (GetText(x, "group"), GetText(x, "name"), GetText(x, "version"), GetText(x, "purl")))
                    .Count(),
                Content = type == Device ? content : WriteAsDevice(bom),
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new CollectionException($"The SBOM is not valid CycloneDX: {Show(ex.Message)}", ex);
        }
    }

    /// <summary>Without the system or its packages, only a part of the machine was read, and it would look safe.</summary>
    private static void CheckSystem(JsonObject bom)
    {
        var components = ImageBomEnricher.Flatten(bom["components"]!.AsArray()).ToList();
        if (!components.Exists(x => (x["type"]?.GetValue<string>() == "operating-system") && !string.IsNullOrWhiteSpace(x["name"]?.GetValue<string>())))
        {
            throw new CollectionException("The SBOM names no operating system, so it does not describe a whole machine.");
        }

        if (!components.Exists(x => x["purl"]?.GetValue<string>() is { } purl && _systemPackages.Any(p => purl.StartsWith(p, StringComparison.OrdinalIgnoreCase))))
        {
            throw new CollectionException("The SBOM lists no package of the operating system. The hub would show the VM as safe.");
        }
    }

    private static string? GetText(JsonObject component, string name) => component[name]?.GetValue<string>();

    // The hub and Dependency-Track know a VM by it
    private static byte[] WriteAsDevice(JsonObject bom)
    {
        bom["metadata"]!["component"]!["type"] = Device;
        return ImageBomEnricher.Write(bom, isIndented: false);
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
    private static void CheckEntries(ReadOnlySpan<byte> json, string subject)
    {
        json = json.StartsWith("\uFEFF"u8) ? json[3..] : json;
        var reader = new Utf8JsonReader(json);
        var (entries, isInComponents) = (0, false);
        try
        {
            while (reader.Read())
            {
                // Half of a character can only be there in this form, and it is noticed only when somebody reads the text
                if ((reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName) && reader.ValueIsEscaped)
                {
                    _ = reader.GetString();
                }

                if (++entries > MaximumEntries)
                {
                    throw new CollectionException($"{subject} has more than {MaximumEntries} entries.");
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
        catch (InvalidOperationException ex)
        {
            throw new CollectionException($"The SBOM is not valid CycloneDX: {Show(ex.Message)}", ex);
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
