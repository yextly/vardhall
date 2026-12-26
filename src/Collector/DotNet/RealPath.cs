namespace Yextly.Vardhall.Collector.DotNet;

internal static class RealPath
{
    // Above the limits of Linux, macOS and Windows, which cannot open such a path either
    private const int MaximumLinks = 64;

    /// <summary>
    /// Follows the links in every part of the path, while ResolveLinkTarget follows only the last one. Returns null when
    /// they never end, as in a link to itself. The result can be missing.
    /// </summary>
    public static string? Find(string path)
    {
        var realPath = Path.GetPathRoot(path)!;
        var remaining = new Stack<string>();
        var links = 0;
        PushParts(path);

        while (remaining.TryPop(out var part))
        {
            if (part == "..")
            {
                realPath = Path.GetDirectoryName(realPath) ?? realPath;
                continue;
            }

            var next = Path.Combine(realPath, part);
            var target = new FileInfo(next).LinkTarget;
            if (target == null)
            {
                realPath = next;
                continue;
            }

            links++;
            if (links > MaximumLinks)
            {
                return null;
            }

            if (Path.IsPathRooted(target))
            {
                realPath = Path.GetPathRoot(Path.GetFullPath(target, realPath))!;
            }

            PushParts(target);
        }

        return realPath;

        void PushParts(string value)
        {
            var parts = value[Path.GetPathRoot(value)!.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts.Where(x => x != ".").Reverse())
            {
                remaining.Push(part);
            }
        }
    }
}
