using Yextly.Vardhall.Collector.CycloneDx;
using Yextly.Vardhall.Collector.DotNet;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class SingleFileTests : IDisposable
{
    private readonly TemporaryFolder _folder = new();

    public void Dispose()
    {
        _folder.Dispose();
    }

    [Theory]
    [InlineData("App")]
    [InlineData("App.exe")]
    [InlineData("Contoso.Json")]
    [InlineData("Contoso.Config")]
    public void TheNameOfTheExecutableDoesNotMatter(string name)
    {
        _folder.Write(name, CreateBundle());

        var bom = Collect();

        Assert.Equal("App", bom.Metadata.Component.Name);
        Assert.Contains(bom.Components, x => x.Purl == "pkg:nuget/Contoso.Json@13.0.3");
        Assert.Equal([$"file:{name}!/Copied.dll"], GetUnidentified(bom));
    }

    [Fact]
    public void AnExecutableThatListsAFileTwiceIsDamaged()
    {
        _folder.Write("App", SampleBundle.Create(("App.deps.json", SampleManifests.Dependencies), ("Copied.dll", "a"), ("Copied.dll", "b")));

        Assert.Contains("damaged", Assert.Throws<CollectionException>(Collect).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoExecutablesInOneFolderDoNotHideTheLibrariesOfEachOther()
    {
        var withoutPackage = SampleManifests.Dependencies
            .Replace("\"Contoso.Json/13.0.3\": { \"type\": \"package\"", "\"Contoso.Json/13.0.3\": { \"type\": \"reference\"", StringComparison.Ordinal);
        _folder.Write("First", CreateBundle());
        _folder.Write("Second", CreateBundle(withoutPackage, "another content"));

        Assert.Equal(["file:First!/Copied.dll", "file:Second!/Contoso.Json.dll", "file:Second!/Copied.dll"], GetUnidentified(Collect()));
    }

    [Fact]
    public void ALibraryOnDiskDoesNotHideTheBundledOne()
    {
        _folder.Write("App", CreateBundle());
        _folder.Write("Contoso.Json.dll", "added later");

        Assert.Equal(["file:App!/Copied.dll", "file:Contoso.Json.dll"], GetUnidentified(Collect()));
    }

    [Fact]
    public void ANativeLibraryLeftOutsideTheExecutableIsExplained()
    {
        _folder.Write("App", CreateBundle());
        _folder.Write("libcontoso.so");

        Assert.Equal(["file:App!/Copied.dll"], GetUnidentified(Collect()));
    }

    [Fact]
    public void ADataFileThatContainsAnExecutableIsNotAnApplication()
    {
        SampleManifests.WriteApplication(_folder);
        _folder.Write("tools.tar", [.. new byte[512], .. CreateBundle()]);

        Assert.Equal(["file:Copied.dll"], GetUnidentified(Collect()));
    }

    [Theory]
    [InlineData(int.MaxValue, 0)]
    [InlineData(-1, 0)]
    [InlineData(5, 0)]
    [InlineData(1, -1_000_000)]
    [InlineData(1, 1_000_000)]
    public void ADamagedExecutableFailsWithAClearMessage(int declaredCount, long offsetError)
    {
        _folder.Write("App", SampleBundle.Create(declaredCount, offsetError, ("App.deps.json", SampleManifests.Dependencies)));

        var exception = Assert.Throws<CollectionException>(Collect);

        Assert.Contains("damaged", exception.Message, StringComparison.Ordinal);
    }

    private static byte[] CreateBundle()
    {
        return CreateBundle(SampleManifests.Dependencies, "content");
    }

    private static byte[] CreateBundle(string dependencies, string libraryContent)
    {
        return SampleBundle.Create(
            ("App.deps.json", dependencies),
            ("App.runtimeconfig.json", SampleManifests.SharedRuntime),
            ("App.dll", "content"),
            ("Contoso.Json.dll", libraryContent),
            ("Lib.dll", "content"),
            ("Copied.dll", libraryContent));
    }

    private static List<string> GetUnidentified(Bom bom)
    {
        return [.. bom.Components.Where(x => x.Properties?.Any(p => p.Name == DotNetCollector.IdentifiedProperty) == true).Select(x => x.BomRef)];
    }

    private Bom Collect()
    {
        return DotNetCollector.Collect(_folder.Directory);
    }
}
