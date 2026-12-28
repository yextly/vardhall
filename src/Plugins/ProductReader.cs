using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Plugins;

/// <summary>Reads support dates in version 1 of the format of endoflife.date. Also those that somebody wrote by hand.</summary>
public static partial class ProductReader
{
    private const string Version = "1.";

    /// <param name="file">The content of the file.</param>
    /// <param name="isOwn">Somebody wrote it by hand, so it does not have to repeat the version and the number of products.</param>
    /// <exception cref="FormatException">Something in it cannot be read. Then nothing of it is used, because a product that is left out looks like one without dates.</exception>
    public static IReadOnlyList<LifecycleProduct> Read(ReadOnlySpan<byte> file, bool isOwn = false)
    {
        SourceFile content;
        try
        {
            content = JsonSerializer.Deserialize(file, SourceContext.Default.SourceFile) ?? throw new FormatException("The file is empty.");
        }
        catch (JsonException ex)
        {
            throw new FormatException($"The file has another format. {ex.Message}", ex);
        }

        if (content.SchemaVersion?.StartsWith(Version, StringComparison.Ordinal) != true && !(isOwn && (content.SchemaVersion == null)))
        {
            throw new FormatException($"The file has version {content.SchemaVersion} of the format, and only version 1 can be read.");
        }

        // The settings of the reader do not cover the elements of a list
        if (content.Result.Any(x => (x == null) || (x.Identifiers?.Contains(null!) == true) || x.Releases.Contains(null!)))
        {
            throw new FormatException("A list has an empty entry.");
        }

        if ((content.Result.Count == 0) || (content.Result.Count != (isOwn ? content.Total ?? content.Result.Count : content.Total)))
        {
            throw new FormatException($"The file has {content.Result.Count} products and says that it has {content.Total?.ToString(CultureInfo.InvariantCulture) ?? "none"}.");
        }

        List<LifecycleProduct> products = [.. content.Result.Select(Create)];
        if (products.DistinctBy(x => x.Id).Count() != products.Count)
        {
            throw new FormatException("Two products have the same name.");
        }

        // One of them could say that the support has ended, and the other that it has not
        return products.Find(x => x.Releases.DistinctBy(r => r.Version).Count() != x.Releases.Count) is { } product ? throw new FormatException($"Two releases of {product.Id} have the same name.") : products;
    }

    private static LifecycleProduct Create(SourceProduct product) => new()
    {
        Id = Require(product.Name, "A product has no name."),
        Name = string.IsNullOrWhiteSpace(product.Label) ? product.Name : product.Label,
        Purls = { (product.Identifiers ?? []).Where(x => x.Type == "purl").Select(x => x.Id) },
        Cpes = { (product.Identifiers ?? []).Where(x => x.Type == "cpe").Select(x => x.Id) },
        IsOperatingSystem = product.Category == "os",
        Releases = { product.Releases.Select(x => Create(product.Name, x)) },
        Aliases = { (product.Aliases ?? []).Where(x => !string.IsNullOrWhiteSpace(x)) },
        PolicyLink = product.Links?.ReleasePolicy ?? "",
        SourceLink = product.Links?.Html ?? "",
    };

    private static LifecycleRelease Create(string product, SourceRelease release)
    {
        var version = Require(release.Name, $"A release of {product} has no name.");
        return new LifecycleRelease
        {
            Version = version,
            Name = string.IsNullOrWhiteSpace(release.Label) ? version : release.Label,
            ActiveSupport = CreateEnd(product, version, release.ActiveEnded, release.ActiveEnd),
            SecuritySupport = CreateEnd(product, version, release.SecurityEnded, release.SecurityEnd),
            ExtendedSupport = CreateEnd(product, version, release.ExtendedEnded, release.ExtendedEnd),
            LatestVersion = release.Latest?.Name ?? "",
            ReleaseNotesLink = release.Latest?.Link ?? "",
        };
    }

    private static SupportEnd? CreateEnd(string product, string version, bool? hasEnded, string? day)
    {
        if ((day != null) && !DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            throw new FormatException($"The release {version} of {product} has a date that is none.");
        }

        return (hasEnded == null) && (day == null) ? null : new SupportEnd { LastDay = day ?? "", HasEnded = hasEnded == true };
    }

    private static string Require(string text, string problem) => string.IsNullOrWhiteSpace(text) ? throw new FormatException(problem) : text;

    private sealed record SourceFile(
        [property: JsonPropertyName("result")] IReadOnlyList<SourceProduct> Result,
        [property: JsonPropertyName("schema_version")] string? SchemaVersion = null,
        [property: JsonPropertyName("total")] int? Total = null);

    private sealed record SourceProduct(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("releases")] IReadOnlyList<SourceRelease> Releases,
        [property: JsonPropertyName("label")] string? Label = null,
        [property: JsonPropertyName("category")] string? Category = null,
        [property: JsonPropertyName("identifiers")] IReadOnlyList<SourceIdentifier>? Identifiers = null,
        [property: JsonPropertyName("aliases")] IReadOnlyList<string>? Aliases = null,
        [property: JsonPropertyName("links")] SourceLinks? Links = null);

    private sealed record SourceLinks(
        [property: JsonPropertyName("html")] string? Html = null,
        [property: JsonPropertyName("releasePolicy")] string? ReleasePolicy = null);

    private sealed record SourceIdentifier(
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("id")] string Id);

    private sealed record SourceRelease
    {
        [JsonPropertyName("name")]
        public required string Name { get; init; }

        [JsonPropertyName("label")]
        public string? Label { get; init; }

        // Required: without it, a release that has ended would pass for a supported one
        [JsonPropertyName("isEol")]
        public required bool SecurityEnded { get; init; }

        [JsonPropertyName("eolFrom")]
        public required string? SecurityEnd { get; init; }

        [JsonPropertyName("isEoas")]
        public bool? ActiveEnded { get; init; }

        [JsonPropertyName("eoasFrom")]
        public string? ActiveEnd { get; init; }

        [JsonPropertyName("isEoes")]
        public bool? ExtendedEnded { get; init; }

        [JsonPropertyName("eoesFrom")]
        public string? ExtendedEnd { get; init; }

        [JsonPropertyName("latest")]
        public SourceVersion? Latest { get; init; }
    }

    private sealed record SourceVersion(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("link")] string? Link = null);

    [JsonSourceGenerationOptions(RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
    [JsonSerializable(typeof(SourceFile))]
    private sealed partial class SourceContext : JsonSerializerContext;
}
