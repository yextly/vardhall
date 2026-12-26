namespace Yextly.Vardhall.Collector.DotNet;

/// <summary>Lists the files of a folder, also the ones behind links to other directories.</summary>
internal static class DeliveredFolder
{
    /// <summary>
    /// Lists every file with its path, which has forward slashes and is relative to the folder. A directory that several
    /// links reach is listed once for each of them. A link back to a directory that contains it adds nothing, so it is not
    /// followed.
    /// </summary>
    public static IReadOnlyList<(string Path, FileInfo File)> ListFiles(DirectoryInfo root)
    {
        var files = new List<(string Path, FileInfo File)>();

        // Only real paths are opened, because the system refuses a path with too many links
        var pending = new Stack<Folder>();
        pending.Push(new Folder(string.Empty, GetRealPath(root), Parent: null));

        while (pending.TryPop(out var folder))
        {
            foreach (var entry in new DirectoryInfo(folder.RealPath).EnumerateFileSystemInfos())
            {
                var path = folder.Path + entry.Name;
                if (entry is FileInfo file)
                {
                    files.Add((path, file));
                    continue;
                }

                var realPath = entry.LinkTarget == null ? entry.FullName : GetRealPath(entry);
                if (!folder.IsInside(realPath))
                {
                    pending.Push(new Folder(path + "/", realPath, folder));
                }
            }
        }

        return [.. files.OrderBy(x => x.Path, StringComparer.Ordinal)];
    }

    private static string GetRealPath(FileSystemInfo directory)
    {
        return RealPath.Find(directory.FullName) ?? throw new CollectionException($"\"{directory.FullName}\" has too many links.");
    }

    private sealed record Folder(string Path, string RealPath, Folder? Parent)
    {
        public bool IsInside(string realPath)
        {
            for (var folder = this; folder != null; folder = folder.Parent)
            {
                if (folder.RealPath == realPath)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
