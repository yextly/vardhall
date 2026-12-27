using System.Text.RegularExpressions;

namespace Yextly.Vardhall.Collector.Images;

/// <summary>
/// For a .NET library that no package manager installed, Syft makes a package URL from the product name in the file, such as
/// "Contoso Tools for .NET" or its translation. No package can have such a name.
/// </summary>
internal static partial class NuGetPackageName
{
    private const string Prefix = "pkg:nuget/";

    /// <summary>Whether this is the URL of a NuGet package with a name that nuget.org does not accept.</summary>
    public static bool IsImpossible(string purl)
    {
        ArgumentNullException.ThrowIfNull(purl);
        if (!purl.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // An @ in the name itself is written as %40
        var name = purl.AsSpan(Prefix.Length);
        var end = name.IndexOfAny('@', '?', '#');
        return !NameRegex().IsMatch(Uri.UnescapeDataString(end < 0 ? name : name[..end]));
    }

    // The rule of nuget.org for new packages
    [GeneratedRegex(@"^[A-Za-z0-9_]+([.-][A-Za-z0-9_]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex NameRegex();
}
