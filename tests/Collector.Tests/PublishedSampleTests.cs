using Yextly.Vardhall.Collector.CycloneDx;
using Yextly.Vardhall.Collector.DotNet;

namespace Yextly.Vardhall.Collector.Tests;

/// <summary>Collects from the real output of dotnet publish, in each form a product can be delivered.</summary>
public sealed class PublishedSampleTests : IClassFixture<PublishedSample>
{
    private readonly PublishedSample _sample;

    public PublishedSampleTests(PublishedSample sample)
    {
        _sample = sample;
    }

    [Theory]
    [InlineData("shared", false)]
    [InlineData("included", true)]
    [InlineData("single-shared", false)]
    [InlineData("single", true)]
    [InlineData("single-compressed", true)]
    public void EveryFormGivesTheSameComponents(string form, bool includesRuntime)
    {
        var bom = DotNetCollector.Collect(new DirectoryInfo(_sample.GetFolder(form)));

        Assert.Equal(
            [
                "Microsoft.Data.Sqlite",
                "Microsoft.Data.Sqlite.Core",
                "Newtonsoft.Json",
                "SQLite",
                "SQLitePCLRaw.bundle_e_sqlite3",
                "SQLitePCLRaw.config.e_sqlite3",
                "SQLitePCLRaw.core",
                "SQLitePCLRaw.provider.e_sqlite3",
            ],
            bom.Components.Where(x => (x.Purl != null) && (x.Type == "library")).Select(x => x.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["Copied.dll"], bom.Components.Where(IsUnidentified).Select(x => x.Name));

        var runtime = Assert.Single(bom.Components, x => x.Name.StartsWith("Microsoft.NETCore.App", StringComparison.Ordinal));
        Assert.Equal(includesRuntime, runtime.Purl != null);
    }

    [Fact]
    public void ALibraryInsideASingleFileKeepsItsFileVersion()
    {
        var bom = DotNetCollector.Collect(new DirectoryInfo(_sample.GetFolder("single-compressed")));

        var component = Assert.Single(bom.Components, IsUnidentified);

        Assert.Contains(component.Properties!, x => (x.Name == DotNetCollector.FileVersionProperty) && (x.Value == "2.1.35.4711"));
    }

    private static bool IsUnidentified(Component component)
    {
        return component.Properties?.Any(x => x.Name == DotNetCollector.IdentifiedProperty) == true;
    }
}
