using Yextly.Vardhall.Collector.DependencyTrack;
using V1 = Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>Brings package URLs, CPE names and the names of operating systems to one form without a version, so they can be compared.</summary>
internal static class SupportKeys
{
    private const string OperatingSystem = "os:";
    private const string DotNet = "pkg:nuget/microsoft.netcore.app";

    // A distribution looks after its own packages until its own end, whatever the project behind them does
    private static readonly string[] _distributions = ["deb", "rpm", "apk", "alpm"];

    // What a package URL of these kinds names can be a whole product. Of the others it is a library, and the CPE name is often a guess
    private static readonly string[] _products = ["generic", "docker", "oci", "github", "bitnami"];

    // A shared runtime has no package URL in our SBOMs, because only its lowest version is known. That is enough for the release line
    private static readonly string[] _runtimes = ["Microsoft.NETCore.App", "Microsoft.AspNetCore.App", "Microsoft.WindowsDesktop.App"];

    public static bool IsFromDistribution(BuildComponent component)
    {
        ArgumentNullException.ThrowIfNull(component);
        return !component.IsOperatingSystem && _distributions.Contains(component.Name.Type, StringComparer.OrdinalIgnoreCase);
    }

    public static IEnumerable<string> Get(BuildComponent component)
    {
        ArgumentNullException.ThrowIfNull(component);

        var name = component.Name.Name;
        if (component.Name.Purl is { } purl)
        {
            yield return NormalizePurl(purl);
        }

        if (component.Cpe is { } cpe && ((component.Name.Purl == null) || _products.Contains(component.Name.Type, StringComparer.OrdinalIgnoreCase)) && NormalizeCpe(cpe) is { } key)
        {
            yield return key;
        }

        if (component.IsOperatingSystem)
        {
            yield return GetOperatingSystem(name);
        }

        if (_runtimes.Any(x => name.Equals(x, StringComparison.OrdinalIgnoreCase) || name.StartsWith($"{x}.Runtime.", StringComparison.OrdinalIgnoreCase)))
        {
            yield return DotNet;
        }
    }

    public static IEnumerable<string> Get(V1.LifecycleProduct product)
    {
        ArgumentNullException.ThrowIfNull(product);

        return product.Purls.Select(NormalizePurl)
            .Concat(product.Cpes.Select(NormalizeCpe).OfType<string>())
            .Concat(product.IsOperatingSystem ? product.Aliases.Prepend(product.Name).Prepend(product.Id).Select(GetOperatingSystem) : []);
    }

    private static string GetOperatingSystem(string name) => OperatingSystem + name.Trim().ToUpperInvariant();

#pragma warning disable CA1308
    private static string NormalizePurl(string purl)
    {
        var name = purl.Split('?', '#')[0];

        // The @ of an npm scope can be written as it is, and is never the one of the version
        var version = name.LastIndexOf('@');
        return Uri.UnescapeDataString((version > 0) && (name[version - 1] != '/') ? name[..version] : name).ToLowerInvariant();
    }

    // Keeps the kind, the vendor and the product
    private static string? NormalizeCpe(string cpe)
    {
        var parts = cpe.StartsWith("cpe:2.3:", StringComparison.OrdinalIgnoreCase) ? cpe["cpe:2.3:".Length..].Split(':')
            : cpe.StartsWith("cpe:/", StringComparison.OrdinalIgnoreCase) ? cpe["cpe:/".Length..].Split(':')
            : [];
        return parts.Length >= 3 ? $"cpe:{parts[0]}:{parts[1]}:{parts[2]}".ToLowerInvariant() : null;
    }
#pragma warning restore CA1308
}
