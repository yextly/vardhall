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
    /// <param name="file">Packed with bzip2.</param>
    /// <param name="codename">Such as noble.</param>
    /// <exception cref="FormatException">It is not the file of this release.</exception>
    public static IReadOnlyList<PackageFixes> Read(byte[] file, string codename)
    {
        try
        {
            using var stream = new BZip2InputStream(new MemoryStream(file));
            using var reader = XmlReader.Create(stream);
            return Read(reader, codename);
        }
        catch (Exception ex) when (ex is SharpZipBaseException or XmlException or EndOfStreamException or IndexOutOfRangeException)
        {
            throw new FormatException("The file is damaged, or not packed with bzip2.", ex);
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
            if ((reader.NodeType == XmlNodeType.EndElement) && (reader.LocalName == "definition"))
            {
                Add(packages, number, statements);
                (number, statements) = (null, []);
            }
            else if ((reader.NodeType == XmlNodeType.Element) && (reader.LocalName == "title") && Title().Match(reader.ReadString()) is { Success: true } title)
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

    [GeneratedRegex(@"\A(?<number>CVE-\d+-\d+) on Ubuntu (?<release>\d+\.\d+)( LTS)? \((?<codename>[a-z]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex Title();

    [GeneratedRegex(@"\A(?<name>\S+) source package in (?<codename>[^\s,]+)(, is affected and has been fixed \(note: '(?<version>[^']+)'\)\.\z)?", RegexOptions.CultureInvariant)]
    private static partial Regex Statement();
}
