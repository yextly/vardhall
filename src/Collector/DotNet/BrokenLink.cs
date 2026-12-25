namespace Yextly.Vardhall.Collector.DotNet;

internal static class BrokenLink
{
    /// <summary>Tells whether the file is a symbolic link to a file that does not exist.</summary>
    public static bool Is(FileInfo file)
    {
        return (file.LinkTarget != null) && (file.ResolveLinkTarget(returnFinalTarget: true)?.Exists != true);
    }
}
