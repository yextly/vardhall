namespace Yextly.Vardhall.Collector.DotNet;

internal static class BrokenLink
{
    /// <summary>Tells whether the file is a symbolic link to a file that does not exist, or to itself.</summary>
    public static bool Is(FileInfo file)
    {
        if (file.LinkTarget == null)
        {
            return false;
        }

        var realPath = RealPath.Find(file.FullName);
        if (realPath == null)
        {
            return true;
        }

        try
        {
            // Unlike File.Exists, this fails when access is denied
            return File.GetAttributes(realPath).HasFlag(FileAttributes.Directory);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
    }
}
