namespace Yextly.Vardhall.Collector.DotNet;

/// <summary>Finds the published applications in a folder, both the ones with a deps.json file and the single-file ones.</summary>
internal static class ApplicationFinder
{
    private const string DependenciesSuffix = ".deps.json";
    private const string RuntimeConfigurationSuffix = ".runtimeconfig.json";

    public static IReadOnlyList<PublishedApplication> Find(DirectoryInfo root)
    {
        var applications = new List<PublishedApplication>();

        foreach (var file in root.EnumerateFiles("*", SearchOption.AllDirectories).OrderBy(x => x.FullName, StringComparer.Ordinal))
        {
            var application = TryRead(root, file);
            if (application != null)
            {
                applications.Add(application);
            }
        }

        if (applications.Count == 0)
        {
            throw new CollectionException($"\"{root.FullName}\" has no deps.json file and no .NET single-file executable. Collect after the publish, on its output folder.");
        }

        return applications;
    }

    private static PublishedApplication? TryRead(DirectoryInfo root, FileInfo file)
    {
        var folder = Path.GetRelativePath(root.FullName, file.DirectoryName!).Replace('\\', '/');
        folder = folder == "." ? string.Empty : folder;

        if (file.Name.EndsWith(DependenciesSuffix, StringComparison.OrdinalIgnoreCase))
        {
            var name = file.Name[..^DependenciesSuffix.Length];
            var configuration = Path.Combine(file.DirectoryName!, name + RuntimeConfigurationSuffix);

            return new PublishedApplication
            {
                Name = name,
                Folder = folder,
                SingleFilePath = null,
                DependenciesJson = File.ReadAllBytes(file.FullName),
                RuntimeConfigurationJson = File.Exists(configuration) ? File.ReadAllBytes(configuration) : null,
                BundledFiles = [],
            };
        }

        if (!IsExecutable(file))
        {
            return null;
        }

        var bundled = SingleFileBundle.TryRead(file.FullName);
        if (bundled == null)
        {
            return null;
        }

        var dependencies = FindBundled(bundled, DependenciesSuffix)
            ?? throw new CollectionException($"\"{file.FullName}\" is a single-file executable without a deps.json file, so its packages are unknown. Publish it with GenerateDependencyFile enabled.");
        var runtimeConfiguration = FindBundled(bundled, RuntimeConfigurationSuffix);

        return new PublishedApplication
        {
            Name = Path.GetFileName(dependencies.Path)[..^DependenciesSuffix.Length],
            Folder = folder,
            SingleFilePath = Path.GetRelativePath(root.FullName, file.FullName).Replace('\\', '/'),
            DependenciesJson = ReadAllBytes(dependencies),
            RuntimeConfigurationJson = runtimeConfiguration == null ? null : ReadAllBytes(runtimeConfiguration),
            BundledFiles = bundled,
        };
    }

    private static bool IsExecutable(FileInfo file)
    {
        if (LibraryFileName.IsLibrary(file.Name) || BrokenLink.Is(file))
        {
            return false;
        }

        using var stream = file.OpenRead();
        return ExecutableHeader.IsPresent(stream);
    }

    private static PublishedFile? FindBundled(IReadOnlyList<PublishedFile> files, string suffix)
    {
        return files.FirstOrDefault(x => !x.Path.Contains('/', StringComparison.Ordinal) && x.Path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    private static byte[] ReadAllBytes(PublishedFile file)
    {
        using var stream = file.Open();
        using var content = new MemoryStream();
        stream.CopyTo(content);
        return content.ToArray();
    }
}
