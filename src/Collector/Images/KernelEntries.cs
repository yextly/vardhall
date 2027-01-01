using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Yextly.Vardhall.Collector.Images;

/// <summary>Syft describes the kernel of a server twice: as the packages of Ubuntu, and as the file in /boot with all its modules. The second one is compared with the original Linux, which does not know what Ubuntu fixed.</summary>
internal static partial class KernelEntries
{
    private const string TypeProperty = "syft:package:type";

    // For which kernels Ubuntu publishes problems outside of Ubuntu Pro, by release. Read on 2027-01-01 in all records that OSV has for Ubuntu. A new kernel
    // has to be added here. Until then, both descriptions stay, as for linux-fips.
    // The release matters: after an upgrade from 24.04, its kernels can still be installed. 26.04 has no problems for linux-hwe-6.17, and for "linux" only
    // those of its own version, 7.0. So a source without a version in its name needs the kernel that the release came with.
    // Not linux-nvidia-5.19 and linux-nvidia-6.14: Ubuntu publishes 862 problems for each, and more than 3,000 for each of the others
    private static readonly Dictionary<string, (string Kernel, HashSet<string> Names)> _sources = new(StringComparer.Ordinal)
    {
        ["22.04"] = ("5.15", CreateSources("""
            aws azure gcp gke gkeop ibm kvm lowlatency nvidia nvidia-tegra oracle raspi riscv
            aws-5.19 azure-5.19 gcp-5.19 hwe-5.19 lowlatency-hwe-5.19 riscv-5.19
            aws-6.2 azure-6.2 gcp-6.2 hwe-6.2 lowlatency-hwe-6.2 nvidia-6.2
            aws-6.5 azure-6.5 gcp-6.5 hwe-6.5 lowlatency-hwe-6.5 nvidia-6.5 oem-6.5 oracle-6.5 riscv-6.5
            aws-6.8 azure-6.8 gcp-6.8 hwe-6.8 ibm-6.8 lowlatency-hwe-6.8 nvidia-6.8 oracle-6.8 riscv-6.8
            """)),
        ["24.04"] = ("6.8", CreateSources("""
            aws azure gcp gke gkeop ibm lowlatency nvidia nvidia-tegra oracle raspi riscv
            oem-6.8 azure-6.11 gcp-6.11 hwe-6.11 lowlatency-hwe-6.11 nvidia-6.11 oem-6.11
            aws-6.14 azure-6.14 gcp-6.14 hwe-6.14 oem-6.14 oracle-6.14 riscv-6.14
            aws-6.17 azure-6.17 gcp-6.17 hwe-6.17 nvidia-6.17 oem-6.17 oracle-6.17 riscv-6.17
            aws-7.0 azure-7.0 gcp-7.0 hwe-7.0 nvidia-7.0 oracle-7.0 riscv-7.0
            """)),
        ["26.04"] = ("7.0", CreateSources("aws azure gcp gke ibm nvidia oracle raspi riscv oem-7.0 oem-7.3")),
        ["26.10"] = ("7.3", CreateSources("aws azure gcp oracle raspi riscv")),
    };

    private static HashSet<string> CreateSources(string names) => ["linux", .. names.Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(x => $"linux-{x}")];

    /// <summary>Removes the kernel and its modules when the package of Ubuntu for exactly this kernel is there, and its problems can be found. Every other kernel stays: a false alarm is better than a problem that nobody sees.</summary>
    /// <remarks>Not for Debian: its package is built from "linux-signed-amd64", and Debian publishes the problems of the kernel for "linux".</remarks>
    /// <param name="bom">The SBOM.</param>
    /// <param name="today">After the standard support of a release, Ubuntu publishes problems only for Ubuntu Pro. See <see cref="SnapPackages.IsSupported"/>.</param>
    /// <returns>The versions of the kernels, and how many entries were removed.</returns>
    public static (IReadOnlyList<string> Versions, int Count) RemoveRepeated(JsonObject bom, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(bom);

        var components = bom["components"] as JsonArray ?? [];
        var packaged = components.OfType<JsonObject>()
            .Select(x => x["purl"]?.GetValue<string>())
            .OfType<string>()
            .Select(x => FindPublished(x, today))
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

        var repeated = components.OfType<JsonObject>().Where(x => FindVersion(x) is { } version && packaged.Contains(version)).ToHashSet();
        var versions = repeated.Select(FindVersion).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var references = repeated.Select(x => x["bom-ref"]?.GetValue<string>()).OfType<string>().ToHashSet(StringComparer.Ordinal);
        components.RemoveAll(x => x is JsonObject component && repeated.Contains(component));

        if (bom["dependencies"] is JsonArray dependencies)
        {
            dependencies.RemoveAll(x => IsReference(x?["ref"], references));
            foreach (var targets in dependencies.Select(x => x?["dependsOn"]).OfType<JsonArray>())
            {
                targets.RemoveAll(x => IsReference(x, references));
            }
        }

        return (versions, repeated.Count);
    }

    private static bool IsReference(JsonNode? item, HashSet<string> references) => item?.GetValue<string>() is { } reference && references.Contains(reference);

    // The version of the kernel that it is, or that it is a module of
    private static string? FindVersion(JsonObject component)
    {
        var properties = (component["properties"] as JsonArray ?? []).OfType<JsonObject>().ToLookup(x => x["name"]?.GetValue<string>(), x => x["value"]?.GetValue<string>());
        if (properties[TypeProperty].Contains("linux-kernel"))
        {
            return component["version"]?.GetValue<string>();
        }

        if (!properties[TypeProperty].Contains("linux-kernel-module"))
        {
            return null;
        }

        // Others are not from this package: what DKMS built, in "updates" and "ubuntu/dkms", and the drivers of NVIDIA, in "kernel/nvidia-580"
        var version = properties["syft:metadata:kernelVersion"].FirstOrDefault();
        return (version != null) && properties["syft:location:0:path"].Any(x => x?.Contains($"lib/modules/{version}/kernel/", StringComparison.Ordinal) == true && !x.Contains("/nvidia", StringComparison.Ordinal)) ? version : null;
    }

    // The version of the kernel in a package of Ubuntu, when its problems can be found
    private static string? FindPublished(string purl, DateOnly today)
    {
        if (SourcePackageName.FindSource(purl) is not { Distribution: "ubuntu", Release: { } release } source
            || Release().Match(release) is not { Success: true } found
            || !SnapPackages.IsSupported(found.Groups["version"].Value, today)
            || !_sources.TryGetValue(found.Groups["version"].Value, out var published)
            || !published.Names.Contains(source.Name)
            || ModulesPackage().Match(SourcePackageName.FindInstalled(purl)!.Name) is not { Success: true } package)
        {
            return null;
        }

        var version = package.Groups["version"].Value;
        return version.StartsWith($"{published.Kernel}.", StringComparison.Ordinal) || NamedVersion().IsMatch(source.Name) ? version : null;
    }

    // As Syft writes it
    [GeneratedRegex(@"\Aubuntu-(?<version>[0-9]{2}\.(04|10))\z", RegexOptions.CultureInvariant)]
    private static partial Regex Release();

    // Such as linux-modules-7.0.0-1024-azure. The original versions that Ubuntu builds for tests have a number that starts with 0, and get no fixes
    [GeneratedRegex(@"\Alinux-modules-(?<version>[0-9]+\.[0-9]+\.[0-9]+-[1-9][0-9]*-[a-z0-9-]+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ModulesPackage();

    // Such as linux-hwe-6.17
    [GeneratedRegex(@"-[0-9]+\.[0-9]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamedVersion();
}
