using System.Globalization;
using System.Text;

namespace Yextly.Vardhall.Collector.Environments;

/// <summary>The one address of an environment, a cluster, a VM or a build, such as bundles/contoso-suite/7.1. With a "/" at the end it is a folder: everything whose path starts with it.</summary>
internal sealed record ItemPath
{
    public const int MaximumLength = 2000;

    private const string Example = "bundles/contoso-suite/7.1";

    private static readonly Dictionary<ItemKind, string> _folders = new()
    {
        [ItemKind.Environment] = "environments",
        [ItemKind.Cluster] = "clusters",
        [ItemKind.Vm] = "vms",
        [ItemKind.Bundle] = "bundles",
        [ItemKind.Container] = "containers",
        [ItemKind.Application] = "applications",
    };

    private ItemPath(ItemKind kind, string name, string? version, bool isFolder)
    {
        (Kind, Name, Version, IsFolder) = (kind, name, version, isFolder);
    }

    public ItemKind Kind { get; }

    /// <summary>For a folder, only the first part of a name, or nothing.</summary>
    public string Name { get; }

    /// <summary>Null for an environment, a cluster, a VM and a folder, because they have none.</summary>
    public string? Version { get; }

    public bool IsFolder { get; }

    /// <summary>Environments, clusters and VMs have no versions, so everything after the kind is their name.</summary>
    public static bool HasVersions(ItemKind kind) => kind is not (ItemKind.Environment or ItemKind.Cluster or ItemKind.Vm);

    /// <param name="kind">What it is.</param>
    /// <param name="name">Its name.</param>
    /// <param name="version">Dependency-Track can have an entry without one, although no upload makes it. Then only the folder with its name leads to it.</param>
    public static ItemPath Create(ItemKind kind, string name, string? version = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        return new ItemPath(kind, name, HasVersions(kind) && !string.IsNullOrEmpty(version) ? version : null, isFolder: HasVersions(kind) && string.IsNullOrEmpty(version));
    }

    /// <summary>Everything of a kind whose name starts like this. With the whole name, all its versions.</summary>
    public static ItemPath CreateFolder(ItemKind kind, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return new ItemPath(kind, name, null, isFolder: true);
    }

    /// <exception cref="CollectionException">It is no path. The message shows a correct one.</exception>
    public static ItemPath Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.Length is 0 or > MaximumLength)
        {
            throw new CollectionException($"A path needs 1 to {MaximumLength} characters, such as {Example}.");
        }

        if (text.StartsWith('/'))
        {
            throw new CollectionException($"A path does not start with \"/\". A correct one is {Example}.");
        }

        if (text.Any(char.IsControl))
        {
            throw new CollectionException($"A path cannot have control characters. A correct one is {Example}.");
        }

        var parts = text.Split('/');
        var kinds = _folders.Where(x => x.Value.Equals(parts[0], StringComparison.OrdinalIgnoreCase)).Select(x => x.Key).ToList();
        if (kinds.Count == 0)
        {
            throw new CollectionException($"A path starts with {string.Join(", ", _folders.Values.SkipLast(1).Select(x => $"{x}/"))} or {_folders.Values.Last()}/, and not with \"{parts[0]}\". A correct one is {Example}.");
        }

        var kind = kinds[0];
        if (parts.Length == 1)
        {
            throw new CollectionException($"\"{text}\" names nothing. Write {_folders[kind]}/ for all of them, or {GetExample(kind)} for one.");
        }

        var isFolder = parts[^1].Length == 0;
        // For all of a kind, nothing is between the kind and the end
        var names = parts[1..(isFolder ? ^1 : ^0)];
        if (names.Contains(""))
        {
            throw new CollectionException($"\"{text}\" has \"//\". A \"/\" at the start or end of a name, and two in a row, are written %2F each. A correct path is {GetExample(kind)}.");
        }

        if (isFolder || !HasVersions(kind))
        {
            return new ItemPath(kind, Decode(text, string.Join('/', names)), null, isFolder);
        }

        return names.Length > 1
            ? new ItemPath(kind, Decode(text, string.Join('/', names[..^1])), Decode(text, names[^1]), isFolder: false)
            : throw new CollectionException($"\"{text}\" has no version. Write {text}/ for all its versions, or add one, as in {GetExample(kind)}.");
    }

    public override string ToString()
    {
        var path = new StringBuilder(_folders[Kind]).Append('/');
        for (var i = 0; i < Name.Length; i++)
        {
            // Only a single one inside a name can stay, or nobody could tell where the name ends
            Append(path, Name[i], canHaveSlash: (i > 0) && (i < Name.Length - 1) && (Name[i - 1] != '/') && (Name[i + 1] != '/'));
        }

        if (Version != null)
        {
            path.Append('/');
            foreach (var character in Version)
            {
                Append(path, character, canHaveSlash: false);
            }
        }
        else if (IsFolder && (Name.Length > 0))
        {
            path.Append('/');
        }

        return path.ToString();
    }

    // A name comes from an SBOM, and a control character in it could change what a terminal shows
    private static bool IsEscaped(char character) => (character is '%' or '/') || char.IsControl(character);

    private static void Append(StringBuilder path, char character, bool canHaveSlash)
    {
        if (IsEscaped(character) && !(canHaveSlash && (character == '/')))
        {
            path.Append(CultureInfo.InvariantCulture, $"%{(int)character:X2}");
        }
        else
        {
            path.Append(character);
        }
    }

    private static string GetExample(ItemKind kind) => kind switch
    {
        ItemKind.Environment => "environments/contoso/test",
        ItemKind.Cluster => "clusters/cluster-1",
        ItemKind.Vm => "vms/web-01",
        ItemKind.Container => "containers/registry.example.com/web/shop/1.4.0",
        ItemKind.Application => "applications/shop-cart/3.1.0",
        _ => Example,
    };

    // Not every escape of an address, because then one item could have many paths
    private static string Decode(string path, string text)
    {
        var parts = text.Split('%');
        var result = new StringBuilder(parts[0]);
        foreach (var part in parts.Skip(1))
        {
            if ((part.Length < 2) || !byte.TryParse(part.AsSpan(0, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var number) || !IsEscaped((char)number))
            {
                throw new CollectionException($"\"{path}\" has a \"%\" that means nothing. Write %25 for \"%\", and %2F for a \"/\" in a version.");
            }

            result.Append((char)number).Append(part, 2, part.Length - 2);
        }

        return result.ToString();
    }
}
