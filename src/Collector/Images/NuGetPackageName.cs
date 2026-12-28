using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Yextly.Vardhall.Collector.Images;

/// <summary>
/// For a .NET library that no package manager installed, Syft makes a package URL from the product name in the file, such as
/// "Contoso Tools for .NET" or its translation. No package can have a name with spaces.
/// </summary>
internal static partial class NuGetPackageName
{
    private const string Prefix = "pkg:nuget/";

    // The columns PURL and PURLCOORDINATES of Dependency-Track 5.2.3
    private const int MaximumLength = 1024;

    /// <summary>Whether this is the URL of a NuGet package with a name that NuGet does not accept, or one that is too long to upload.</summary>
    public static bool IsUnusable(string purl)
    {
        ArgumentNullException.ThrowIfNull(purl);
        if (!purl.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // An @ in the name itself is written as %40
        var name = purl.AsSpan(Prefix.Length);
        var end = name.IndexOfAny('@', '?', '#');
        return !NameRegex().IsMatch(Uri.UnescapeDataString(end < 0 ? name : name[..end])) || (GetStoredLength(purl) > MaximumLength);
    }

    // packageurl-java 1.5.0 writes each byte outside of ASCII with nine characters, such as %FFFFFFD0 instead of %D0
    private static int GetStoredLength(string purl)
    {
        var bytes = Encoding.UTF8.GetBytes(purl);
        var length = Prefix.Length;
        for (var i = Prefix.Length; i < bytes.Length; i++)
        {
            var isEscaped = (bytes[i] == '%') && (i + 2 < bytes.Length) && char.IsAsciiHexDigit((char)bytes[i + 1]) && char.IsAsciiHexDigit((char)bytes[i + 2]);
            var value = isEscaped ? byte.Parse(bytes.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) : bytes[i];
            i += isEscaped ? 2 : 0;
            length += value >= 0x80 ? 9
                : char.IsAsciiLetterOrDigit((char)value) || ((char)value is '-' or '.' or '_' or '~') ? 1
                // Not escaped, one of each separates the parts of the URL and stays as it is. The rest is rather counted too long than too short
                : !isEscaped && ((char)value is '@' or '?' or '#') && !bytes.AsSpan(Prefix.Length, i - Prefix.Length).Contains(value) ? 1
                : 3;
        }

        return length;
    }

    // The rule of NuGet itself. nuget.org takes only ASCII for new packages, but an old or a private one can have other letters
    [GeneratedRegex(@"^\w+([.-]\w+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex NameRegex();
}
