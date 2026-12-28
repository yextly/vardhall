using Yextly.Vardhall.Plugins;

namespace Yextly.Vardhall.Hub.Reading;

/// <param name="Products">The support dates that the user gave, for what no public source has or has differently.</param>
/// <param name="LowestKubernetes">The lowest release of Kubernetes that somebody runs, for clusters without an SBOM. Null when the user did not say it.</param>
internal sealed record SupportSettings(IReadOnlyList<SupportProduct> Products, Version? LowestKubernetes)
{
    public const string FileOption = "support-dates";
    public const string KubernetesOption = "kubernetes-version";

    /// <exception cref="WebHostException">The file cannot be used.</exception>
    /// <exception cref="IOException">There is no such file.</exception>
    public static SupportSettings Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        return new SupportSettings(ReadProducts(configuration[FileOption]), ReadRelease(configuration[KubernetesOption]));
    }

    private static Version? ReadRelease(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null
        : KubernetesRelease.Parse(text.Trim()) ?? throw new WebHostException($"--{KubernetesOption} needs a release of Kubernetes, such as 1.33.");

    private static IReadOnlyList<SupportProduct> ReadProducts(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return [];
        }

        try
        {
            return [.. ProductReader.Read(File.ReadAllBytes(fileName), isOwn: true)
                .Select(SupportProduct.Create)
                .Select(x => x with { Releases = [.. x.Releases.Select(r => r with { IsOwn = true })] })];
        }
        catch (FormatException ex)
        {
            throw new WebHostException($"The support dates in {fileName} cannot be used. {ex.Message}", ex);
        }
    }
}
