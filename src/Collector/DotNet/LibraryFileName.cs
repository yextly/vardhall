using System.Text.RegularExpressions;

namespace Yextly.Vardhall.Collector.DotNet;

internal static partial class LibraryFileName
{
    public static bool IsLibrary(string fileName)
    {
        return LibraryRegex().IsMatch(fileName);
    }

    public static bool IsLibraryOrExecutable(string fileName)
    {
        return IsLibrary(fileName) || fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    // Linux libraries can end with a version, such as libfoo.so.1.2
    [GeneratedRegex(@"\.(dll|dylib|so(\.\d+)*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LibraryRegex();
}
