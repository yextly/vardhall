using Yextly.Vardhall.Plugins;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>The support dates that the user gave, for what no public source has or has differently.</summary>
internal sealed record SupportSettings(IReadOnlyList<SupportProduct> Products)
{
    public const string FileOption = "support-dates";

    /// <exception cref="WebHostException">The file cannot be used.</exception>
    /// <exception cref="IOException">There is no such file.</exception>
    public static SupportSettings Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var fileName = configuration[FileOption];
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return new SupportSettings([]);
        }

        try
        {
            return new SupportSettings([.. ProductReader.Read(File.ReadAllBytes(fileName), isOwn: true)
                .Select(SupportProduct.Create)
                .Select(x => x with { Releases = [.. x.Releases.Select(r => r with { IsOwn = true })] })]);
        }
        catch (FormatException ex)
        {
            throw new WebHostException($"The support dates in {fileName} cannot be used. {ex.Message}", ex);
        }
    }
}
