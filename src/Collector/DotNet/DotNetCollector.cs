using Microsoft.Extensions.DependencyModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Yextly.Vardhall.Collector.CycloneDx;
using Dependency = Yextly.Vardhall.Collector.CycloneDx.Dependency;

namespace Yextly.Vardhall.Collector.DotNet;

/// <summary>
/// Lists what a published .NET application delivers. A NuGet identity is given only to what the build restored as a
/// package. Every other library is listed as unidentified, because its file version is not a package version.
/// </summary>
internal sealed class DotNetCollector
{
    public const string IdentifiedProperty = "vardhall:identified";
    public const string KindProperty = "vardhall:dotnet:kind";
    public const string FilePathProperty = "vardhall:file:path";
    public const string FileVersionProperty = "vardhall:file:version";
    public const string RuntimeProperty = "vardhall:dotnet:runtime";

    private const string RuntimePackPrefix = "runtimepack.";

    private readonly DirectoryInfo _root;
    private readonly Dictionary<string, Component> _components = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SortedSet<string>> _dependencies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PublishedFile> _deliveredFiles = new(StringComparer.Ordinal);
    private readonly HashSet<string> _deliveredPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _explainedFiles = new(StringComparer.OrdinalIgnoreCase);

    private DotNetCollector(DirectoryInfo root)
    {
        _root = root;
    }

    public static Bom Collect(DirectoryInfo root)
    {
        ArgumentNullException.ThrowIfNull(root);

        if (!root.Exists)
        {
            throw new CollectionException($"The folder \"{root.FullName}\" does not exist.");
        }

        return new DotNetCollector(root).Collect();
    }

    private static DependencyContext ReadDependencies(PublishedApplication application)
    {
        try
        {
            using var reader = new DependencyContextJsonReader();
            using var stream = new MemoryStream(application.DependenciesJson);
            return reader.Read(stream);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            throw new CollectionException($"The deps.json file of \"{application.Name}\" cannot be read: {ex.Message}", ex);
        }
    }

    private static bool IsRestoredByTheBuild(RuntimeLibrary library)
    {
        return IsPackage(library) || IsRuntimePack(library) || IsProject(library);
    }

    private static bool IsPackage(RuntimeLibrary library) => library.Type.Equals("package", StringComparison.OrdinalIgnoreCase);

    private static bool IsProject(RuntimeLibrary library) => library.Type.Equals("project", StringComparison.OrdinalIgnoreCase);

    private static bool IsRuntimePack(RuntimeLibrary library) => library.Type.Equals("runtimepack", StringComparison.OrdinalIgnoreCase);

    private static string CreatePurl(string name, string version)
    {
        return $"pkg:nuget/{Uri.EscapeDataString(name)}@{Uri.EscapeDataString(version)}";
    }

    private static string Combine(string folder, string path)
    {
        return folder.Length == 0 ? path : $"{folder}/{path}";
    }

    /// <summary>
    /// Lists the files of a library, each with its path in the package and the one it has when a publish for one platform
    /// copies it next to the application.
    /// </summary>
    private static IEnumerable<(string PackagePath, string CopiedPath)> GetFiles(RuntimeLibrary library)
    {
        var files = library.RuntimeAssemblyGroups
            .Concat(library.NativeLibraryGroups)
            .SelectMany(x => x.RuntimeFiles)
            .Select(x => (x.Path, Path.GetFileName(x.Path)));
        var resources = library.ResourceAssemblies.Select(x => (x.Path, $"{x.Locale}/{Path.GetFileName(x.Path)}"));

        return files.Concat(resources);
    }

    private static string GetBundledPath(PublishedApplication application, string path)
    {
        return $"{application.SingleFilePath}!/{path}";
    }

    private static bool IsLibraryOrExecutable(PublishedFile file)
    {
        if (LibraryFileName.IsLibraryOrExecutable(file.Path))
        {
            return true;
        }

        if (file.IsBrokenLink)
        {
            return false;
        }

        using var stream = file.Open();
        return ExecutableHeader.IsPresent(stream);
    }

    private Bom Collect()
    {
        var applications = ApplicationFinder.Find(_root)
            .Select(x => (Application: x, Context: ReadDependencies(x)))
            .ToList();

        foreach (var file in EnumerateDeliveredFiles(applications.Select(x => x.Application)))
        {
            _deliveredFiles.Add(file.Path, file);
            _deliveredPaths.Add(file.Path);
        }

        // Every application first, because a file can be explained by an application of a parent folder
        foreach (var (application, context) in applications)
        {
            ExplainFiles(application, context);
        }

        var roots = new List<(PublishedApplication Application, Component Component)>();
        foreach (var (application, context) in applications)
        {
            roots.Add((application, AddApplication(application, context)));
        }

        foreach (var file in _deliveredFiles.Values)
        {
            if (!_explainedFiles.Contains(file.Path) && IsLibraryOrExecutable(file))
            {
                AddUnidentified(file);
            }
        }

        var subject = GetSubject(roots);

        return new Bom
        {
            Metadata = new Metadata { Component = subject },
            Components = [.. _components.Values.Where(x => x.BomRef != subject.BomRef).OrderBy(x => x.BomRef, StringComparer.Ordinal)],
            Dependencies = [.. _dependencies
                .OrderBy(x => x.Key, StringComparer.Ordinal)
                .Select(x => new Dependency { Ref = x.Key, DependsOn = [.. x.Value] })],
        };
    }

    private Component GetSubject(List<(PublishedApplication Application, Component Component)> roots)
    {
        // An application that references another one is published together with it
        var referenced = _dependencies.Values.SelectMany(x => x).ToHashSet(StringComparer.Ordinal);
        var top = roots.Where(x => (x.Application.Folder.Length == 0) && !referenced.Contains(x.Component.BomRef)).ToList();
        if (top.Count == 1)
        {
            return top[0].Component with { Type = "application" };
        }

        // Several applications share the folder, so none of them stands for all
        var subject = new Component { Type = "application", BomRef = $"folder:{_root.Name}", Name = _root.Name };
        _dependencies[subject.BomRef] = new SortedSet<string>(roots.Select(x => x.Component.BomRef), StringComparer.Ordinal);
        return subject;
    }

    private void ExplainFiles(PublishedApplication application, DependencyContext context)
    {
        foreach (var library in context.RuntimeLibraries.Where(IsRestoredByTheBuild))
        {
            foreach (var (packagePath, copiedPath) in GetFiles(library))
            {
                var path = FindDelivered(application, packagePath) ?? FindDelivered(application, copiedPath);
                if (path != null)
                {
                    _explainedFiles.Add(path);
                }
            }
        }

        if (application.SingleFilePath != null)
        {
            _explainedFiles.Add(application.SingleFilePath);
        }
        else
        {
            _explainedFiles.UnionWith(GetHostPaths(application));
        }
    }

    // A single file can leave some libraries outside, next to it
    private string? FindDelivered(PublishedApplication application, string path)
    {
        var bundled = GetBundledPath(application, path);
        if ((application.SingleFilePath != null) && _deliveredPaths.Contains(bundled))
        {
            return bundled;
        }

        var onDisk = Combine(application.Folder, path);
        return _deliveredPaths.Contains(onDisk) ? onDisk : null;
    }

    private static string[] GetHostPaths(PublishedApplication application)
    {
        return [Combine(application.Folder, application.Name), Combine(application.Folder, $"{application.Name}.exe")];
    }

    private Component AddApplication(PublishedApplication application, DependencyContext context)
    {
        // The first library of deps.json is the application itself
        if (context.RuntimeLibraries.Count == 0)
        {
            throw new CollectionException($"The deps.json file of \"{application.Name}\" lists no library.");
        }

        var rootLibrary = context.RuntimeLibraries[0];

        var refs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var library in context.RuntimeLibraries.Where(IsRestoredByTheBuild))
        {
            var component = CreateComponent(library);
            _components.TryAdd(component.BomRef, component);
            refs[library.Name] = component.BomRef;
        }

        foreach (var library in context.RuntimeLibraries.Where(x => refs.ContainsKey(x.Name)))
        {
            GetDependencies(refs[library.Name]).UnionWith(library.Dependencies
                .Where(x => refs.ContainsKey(x.Name))
                .Select(x => refs[x.Name]));
        }

        if (!refs.TryGetValue(rootLibrary.Name, out var rootRef))
        {
            throw new CollectionException($"The first library of \"{application.Name}\" has the type \"{rootLibrary.Type}\", which is not an application.");
        }

        // Without a host it can be a plugin, which uses the runtime of the application that loads it
        var isExecutable = (application.SingleFilePath != null) || GetHostPaths(application).Any(_deliveredPaths.Contains);
        if (isExecutable && (application.RuntimeConfigurationJson == null) && !context.RuntimeLibraries.Any(IsRuntimePack))
        {
            throw new CollectionException($"\"{application.Name}\" has no runtimeconfig.json file, so its .NET runtime is unknown.");
        }

        foreach (var framework in ReadSharedFrameworks(application))
        {
            var component = CreateComponent(framework);
            _components.TryAdd(component.BomRef, component);
            GetDependencies(rootRef).Add(component.BomRef);
        }

        return _components[rootRef];
    }

    private static IReadOnlyList<SharedFramework> ReadSharedFrameworks(PublishedApplication application)
    {
        if (application.RuntimeConfigurationJson == null)
        {
            return [];
        }

        try
        {
            return RuntimeConfiguration.ReadSharedFrameworks(application.RuntimeConfigurationJson);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new CollectionException($"The runtimeconfig.json file of \"{application.Name}\" cannot be read: {ex.Message}", ex);
        }
    }

    private static Component CreateComponent(RuntimeLibrary library)
    {
        if (IsProject(library))
        {
            return new Component
            {
                Type = "library",
                BomRef = $"project:{library.Name}@{library.Version}",
                Name = library.Name,
                Version = library.Version,
                Properties = [new Property { Name = KindProperty, Value = "project" }],
            };
        }

        // The prefix exists only in deps.json. The package on nuget.org does not have it.
        var isRuntimePack = IsRuntimePack(library);
        var name = isRuntimePack && library.Name.StartsWith(RuntimePackPrefix, StringComparison.OrdinalIgnoreCase)
            ? library.Name[RuntimePackPrefix.Length..]
            : library.Name;
        var purl = CreatePurl(name, library.Version);

        return new Component
        {
            Type = isRuntimePack ? "framework" : "library",
            BomRef = purl,
            Name = name,
            Version = library.Version,
            Purl = purl,
            Properties = isRuntimePack ? [new Property { Name = RuntimeProperty, Value = "included" }] : null,
        };
    }

    /// <summary>
    /// The version is only the lowest one the application accepts, so the component has no package URL: matched against
    /// vulnerabilities, it would report ones that the installed runtime does not have.
    /// </summary>
    private static Component CreateComponent(SharedFramework framework)
    {
        return new Component
        {
            Type = "framework",
            BomRef = $"framework:{framework.Name}@{framework.MinimumVersion}",
            Name = framework.Name,
            Version = framework.MinimumVersion,
            Properties = [new Property { Name = RuntimeProperty, Value = "shared-minimum" }],
        };
    }

    private SortedSet<string> GetDependencies(string bomRef)
    {
        if (!_dependencies.TryGetValue(bomRef, out var dependencies))
        {
            dependencies = new SortedSet<string>(StringComparer.Ordinal);
            _dependencies.Add(bomRef, dependencies);
        }

        return dependencies;
    }

    private IEnumerable<PublishedFile> EnumerateDeliveredFiles(IEnumerable<PublishedApplication> applications)
    {
        var onDisk = _root.EnumerateFiles("*", SearchOption.AllDirectories)
            .Select(x => new PublishedFile
            {
                Path = Path.GetRelativePath(_root.FullName, x.FullName).Replace('\\', '/'),
                DiskFileName = x.FullName,
                IsBrokenLink = BrokenLink.Is(x),
                Open = x.OpenRead,
            });
        var bundled = applications.SelectMany(x => x.BundledFiles.Select(file => file with { Path = GetBundledPath(x, file.Path) }));

        return onDisk.Concat(bundled);
    }

    private void AddUnidentified(PublishedFile file)
    {
        var properties = new List<Property>
        {
            new() { Name = IdentifiedProperty, Value = "false" },
            new() { Name = FilePathProperty, Value = file.Path },
        };

        var fileVersion = file.IsBrokenLink ? null : ReadFileVersion(file);
        if (!string.IsNullOrWhiteSpace(fileVersion))
        {
            properties.Add(new Property { Name = FileVersionProperty, Value = fileVersion });
        }

        var bomRef = $"file:{file.Path}";
        _components.TryAdd(bomRef, new Component
        {
            Type = "library",
            BomRef = bomRef,
            Name = Path.GetFileName(file.Path),
            Hashes = file.IsBrokenLink ? null : [new Hash { Alg = "SHA-256", Content = ComputeHash(file) }],
            Properties = properties,
        });
    }

    private static string ComputeHash(PublishedFile file)
    {
        using var stream = file.Open();
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static string? ReadFileVersion(PublishedFile file)
    {
        if (file.DiskFileName != null)
        {
            return FileVersionInfo.GetVersionInfo(file.DiskFileName).FileVersion;
        }

        // FileVersionInfo reads only from disk
        var temporaryFileName = Path.GetTempFileName();
        try
        {
            using (var source = file.Open())
            using (var destination = File.Create(temporaryFileName))
            {
                source.CopyTo(destination);
            }

            return FileVersionInfo.GetVersionInfo(temporaryFileName).FileVersion;
        }
        finally
        {
            File.Delete(temporaryFileName);
        }
    }
}
