using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using ICSharpCode.SharpZipLib;
using ICSharpCode.SharpZipLib.BZip2;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.FixedVersionsPlugin;

/// <summary>Reads the OVAL file that Canonical publishes for one release of Ubuntu.</summary>
/// <remarks>
/// Without the kernel, which a container does not run, and without the fixes that need Ubuntu Pro. Both are other sentences in the file:
/// "linux kernel in noble was …" and "… source package in esm-apps/noble, …".
/// </remarks>
internal static partial class UbuntuReader
{
    /// <summary>In characters. The largest file, the one for 22.04, had 414 million on 2026-12-28.</summary>
    public const long LargestFile = 1024 * 1024 * 1024;

    /// <summary>The files have 6 levels. The reader remembers each one that is open.</summary>
    private const int DeepestLevel = 100;

    /// <param name="file">Packed with bzip2.</param>
    /// <param name="codename">Such as noble.</param>
    /// <param name="limit">Counted while it is read, because a small file can become a very large one.</param>
    /// <exception cref="FormatException">It is not the file of this release.</exception>
    public static IReadOnlyList<PackageFixes> Read(byte[] file, string codename, long limit = LargestFile)
    {
        try
        {
            using var stream = new ShortValueStream(new BZip2InputStream(new MemoryStream(file)));
            // Whatever the file says about its encoding, because in another one a "<" is not one byte
            using var text = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
            using var reader = XmlReader.Create(text, new XmlReaderSettings { MaxCharactersInDocument = limit, NameTable = new ShortNameTable() });
            return Read(reader, codename);
        }
        catch (Exception ex) when (ex is SharpZipBaseException or XmlException or EndOfStreamException or IndexOutOfRangeException)
        {
            throw new FormatException("The file is damaged, too large, or not packed with bzip2.", ex);
        }
    }

    private static List<PackageFixes> Read(XmlReader reader, string codename)
    {
        var packages = new Dictionary<string, PackageFixes>(StringComparer.Ordinal);
        string? release = null;
        string? number = null;
        var statements = new List<(string Name, string? Version)>();

        while (reader.Read())
        {
            if (reader.Depth > DeepestLevel)
            {
                throw new XmlException("It has too many levels.");
            }

            if ((reader.NodeType == XmlNodeType.EndElement) && (reader.LocalName == "definition"))
            {
                Add(packages, number, statements);
                (number, statements) = (null, []);
            }
            else if ((reader.NodeType == XmlNodeType.Element) && (reader.LocalName == "title")
                && reader.Read() && (reader.NodeType == XmlNodeType.Text) && Title().Match(reader.Value) is { Success: true } title)
            {
                if (title.Groups["codename"].Value != codename)
                {
                    throw new FormatException("It is the file of another release.");
                }

                (release, number) = (title.Groups["release"].Value, title.Groups["number"].Value);
            }
            else if ((reader.NodeType == XmlNodeType.Element) && (reader.LocalName == "criterion") && (reader.GetAttribute("comment") is { } comment)
                // Most of the file is about the kernel
                && comment.Contains(" source package in ", StringComparison.Ordinal)
                && Statement().Match(comment) is { Success: true } statement && (statement.Groups["codename"].Value == codename))
            {
                statements.Add((statement.Groups["name"].Value, statement.Groups["version"] is { Success: true, Value: var version } ? version : null));
            }
        }

        if ((release == null) || (packages.Count == 0))
        {
            throw new FormatException("There is no fix in it.");
        }

        foreach (var package in packages.Values)
        {
            package.Release = $"ubuntu-{release}";
        }

        return [.. packages.Values];
    }

    private static void Add(Dictionary<string, PackageFixes> packages, string? number, IEnumerable<(string Name, string? Version)> statements)
    {
        if (number == null)
        {
            return;
        }

        foreach (var package in statements.GroupBy(x => x.Name, x => x.Version))
        {
            // Anything but "has been fixed" means that it can still be affected
            if (package.Contains(null))
            {
                continue;
            }

            if (!packages.TryGetValue(package.Key, out var fixes))
            {
                packages.Add(package.Key, fixes = new PackageFixes { Name = package.Key });
            }

            fixes.Fixes.AddRange(package.Distinct().Select(x => new Fix { Number = number, Version = x, Link = $"https://ubuntu.com/security/{number}" }));
        }
    }

    // All of them have a maximum, because each one is copied into many answers
    [GeneratedRegex(@"\A(?<number>CVE-\d{4}-\d{1,10}) on Ubuntu (?<release>\d{2}\.\d{2})( LTS)? \((?<codename>[a-z]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex Title();

    [GeneratedRegex(@"\A(?<name>\S{1,200}) source package in (?<codename>[^\s,]{1,200})(, is affected and has been fixed \(note: '(?<version>[^']{1,200})'\)\.\z)?", RegexOptions.CultureInvariant)]
    private static partial Regex Statement();
}
