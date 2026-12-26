namespace Yextly.Vardhall.Collector.DotNet;

internal static class BrokenLink
{
    /// <summary>Tells whether the file is a symbolic link to a file that does not exist, or to itself.</summary>
    public static bool Is(FileInfo file)
    {
        return (file.LinkTarget != null) && !File.Exists(RealPath.Find(file.FullName));
    }
}
