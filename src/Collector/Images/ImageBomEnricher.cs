using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using Yextly.Vardhall.Collector.Uploads;

namespace Yextly.Vardhall.Collector.Images;

/// <summary>Adds what vulnerability data needs to the CycloneDX SBOM that another tool wrote. Only package URLs that cannot be right are removed, and the second description of a kernel.</summary>
internal static class ImageBomEnricher
{
    public const string AliasProperty = "vardhall:alias-of";

    /// <summary>Lists each .NET runtime built by a distribution a second time, under its name on nuget.org.</summary>
    /// <returns>The package URLs added.</returns>
    public static IReadOnlyList<string> AddRuntimeNames(JsonObject bom) => Change(bom, Add);

    /// <summary>Lists the source package of each installed package of Ubuntu, Debian or Alpine, once for all that were built from it.</summary>
    /// <returns>The source packages added.</returns>
    public static IReadOnlyList<SourcePackageName> AddSourcePackages(JsonObject bom) => Change(bom, AddSources);

    /// <summary>Removes the package URL of each component whose name cannot be the one of a NuGet package, or whose URL is too long. The component stays, as one that is not identified.</summary>
    /// <remarks>Dependency-Track 5.2.3 makes every letter outside of ASCII longer, and refuses the whole SBOM when one URL no longer fits.</remarks>
    /// <returns>The names of these components.</returns>
    public static IReadOnlyList<string> RemoveUnusableNames(JsonObject bom) => Change(bom, RemoveUnusable);

    /// <summary>Adds the release to the Ubuntu packages inside snaps.</summary>
    /// <param name="bom">The SBOM.</param>
    /// <param name="root">See <see cref="SnapPackages.AddReleases"/>.</param>
    /// <param name="today">See <see cref="SnapPackages.AddReleases"/>.</param>
    public static SnapPackages AddSnapReleases(JsonObject bom, DirectoryInfo? root, DateOnly today) => Change(bom, x => SnapPackages.AddReleases(x, root, today));

    /// <summary>See <see cref="KernelEntries.RemoveRepeated"/>.</summary>
    public static (IReadOnlyList<string> Versions, int Count) RemoveRepeatedKernels(JsonObject bom, DateOnly today) => Change(bom, x => KernelEntries.RemoveRepeated(x, today));

    private static T Change<T>(JsonObject bom, Func<JsonObject, T> change)
    {
        ArgumentNullException.ThrowIfNull(bom);

        try
        {
            return change(bom);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            // A value has another type than CycloneDX allows, or is there twice
            throw new CollectionException($"The SBOM is not valid CycloneDX: {SbomUpload.Show(ex.Message)}", ex);
        }
    }

    public static JsonObject Read(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);

        try
        {
            // Tools on Windows often start a file with this mark
            var json = content.AsSpan();
            json = json.StartsWith("\uFEFF"u8) ? json[3..] : json;
            if (!Utf8.IsValid(json))
            {
                // .NET would replace what it cannot read
                throw new CollectionException("The SBOM is not valid CycloneDX: a text in it is not UTF-8.");
            }

            if ((JsonNode.Parse(json) is JsonObject bom) && (bom["bomFormat"]?.GetValue<string>() == "CycloneDX"))
            {
                return bom;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new CollectionException($"The SBOM cannot be read: {SbomUpload.Show(ex.Message)}", ex);
        }

        throw new CollectionException("The file is not a CycloneDX SBOM in JSON.");
    }

    /// <param name="bom">The SBOM.</param>
    /// <param name="isIndented">Whether people can read it. It is larger then.</param>
    /// <exception cref="CollectionException">A text in it is damaged, which .NET notices only now.</exception>
    public static byte[] Write(JsonObject bom, bool isIndented = true)
    {
        ArgumentNullException.ThrowIfNull(bom);

        try
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = isIndented, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                bom.WriteTo(writer);
            }

            return stream.ToArray();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            throw new CollectionException($"The SBOM is not valid CycloneDX: {SbomUpload.Show(ex.Message)}", ex);
        }
    }

    private static List<string> RemoveUnusable(JsonObject bom)
    {
        if (bom["components"] is not JsonArray components)
        {
            throw new CollectionException("The SBOM has no components.");
        }

        var changed = Flatten(components).Where(x => GetText(x, "purl") is { } purl && NuGetPackageName.IsUnusable(purl)).ToList();
        changed.ForEach(x => x.Remove("purl"));
        return [.. changed.Select(x => GetText(x, "name") ?? "")];
    }

    private static List<string> Add(JsonObject bom)
    {
        if (bom["components"] is not JsonArray components)
        {
            throw new CollectionException("The SBOM has no components.");
        }

        var all = Flatten(components).ToList();
        var known = all.Select(x => GetText(x, "purl")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = new List<string>();

        foreach (var component in all)
        {
            var purl = GetText(component, "purl");
            var published = purl == null ? null : RuntimePackageName.FindPublishedPurl(purl);
            if ((published == null) || !known.Add(published))
            {
                continue;
            }

            var separator = published.LastIndexOf('@');
            components.Add((JsonNode)new JsonObject
            {
                ["type"] = "framework",
                ["bom-ref"] = published,
                ["name"] = published["pkg:nuget/".Length..separator],
                ["version"] = Uri.UnescapeDataString(published[(separator + 1)..]),
                ["purl"] = published,
                ["properties"] = new JsonArray(new JsonObject { ["name"] = AliasProperty, ["value"] = purl }),
            });
            added.Add(published);
        }

        return added;
    }

    private static List<SourcePackageName> AddSources(JsonObject bom)
    {
        if (bom["components"] is not JsonArray components)
        {
            throw new CollectionException("The SBOM has no components.");
        }

        var purls = Flatten(components).Select(x => GetText(x, "purl")).OfType<string>().ToList();

        // An installed package with the name of its source is already searched the right way, and an earlier run can have added others
        var known = purls.Select(SourcePackageName.FindInstalled).OfType<SourcePackageName>().ToHashSet();
        var sources = purls
            .Select(x => (Purl: x, Source: SourcePackageName.FindSource(x)))
            .Where(x => (x.Source != null) && !known.Contains(x.Source))
            .GroupBy(x => x.Source!, x => x.Purl)
            .ToList();

        foreach (var source in sources)
        {
            components.Add((JsonNode)new JsonObject
            {
                ["type"] = "library",
                ["bom-ref"] = source.Key.Purl,
                ["name"] = source.Key.Name,
                ["version"] = source.Key.Version,
                ["purl"] = source.Key.Purl,
                ["properties"] = new JsonArray([.. source.Distinct(StringComparer.Ordinal).Select(x => (JsonNode)new JsonObject { ["name"] = AliasProperty, ["value"] = x })]),
            });
        }

        return [.. sources.Select(x => x.Key)];
    }

    /// <summary>Lists the components, also the ones inside others.</summary>
    public static IEnumerable<JsonObject> Flatten(JsonArray components)
    {
        ArgumentNullException.ThrowIfNull(components);

        foreach (var component in components.OfType<JsonObject>())
        {
            yield return component;

            if (component["components"] is JsonArray children)
            {
                foreach (var child in Flatten(children))
                {
                    yield return child;
                }
            }
        }
    }

    private static string? GetText(JsonObject component, string name) => component[name]?.GetValue<string>();
}
