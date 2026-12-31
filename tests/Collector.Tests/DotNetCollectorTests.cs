using System.Text.Json;
using Yextly.Vardhall.Collector.CycloneDx;
using Yextly.Vardhall.Collector.DotNet;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class DotNetCollectorTests : IDisposable
{
    private readonly TemporaryFolder _folder = new();

    public void Dispose()
    {
        _folder.Dispose();
    }

    [Fact]
    public void PackagesHaveAPackageUrlWithTheirPackageVersion()
    {
        SampleManifests.WriteApplication(_folder);

        var bom = Collect();

        Assert.Equal(
            ["pkg:nuget/Contoso.Json@13.0.3", "pkg:nuget/Contoso.Native@4.5.6-beta%2B7"],
            bom.Components.Where(x => x.Purl != null).Select(x => x.Purl));
    }

    [Fact]
    public void TheApplicationIsTheSubjectAndDependsOnItsPackages()
    {
        SampleManifests.WriteApplication(_folder);

        var bom = Collect();

        Assert.Equal(("application", "App", "1.2.3"), (bom.Metadata.Component.Type, bom.Metadata.Component.Name, bom.Metadata.Component.Version));
        Assert.Contains("pkg:nuget/Contoso.Json@13.0.3", GetDependencies(bom, bom.Metadata.Component.BomRef));
        Assert.Equal(["pkg:nuget/Contoso.Native@4.5.6-beta%2B7"], GetDependencies(bom, "pkg:nuget/Contoso.Json@13.0.3"));
    }

    [Fact]
    public void ACopiedLibraryIsUnidentifiedAndHasNoPackageUrl()
    {
        SampleManifests.WriteApplication(_folder);

        var component = Assert.Single(GetUnidentified(Collect()));

        Assert.Equal("Copied.dll", component.Name);
        Assert.Null(component.Purl);
        Assert.Null(component.Version);
        Assert.Equal("ed7002b439e9ac845f22357d822bac1444730fbdb6016d3ec9432297b9ec9f73", Assert.Single(component.Hashes!).Content);
    }

    [Theory]
    [InlineData("""{ "x/1": { "type": "package" }, "x/1": { "type": "package" } }""")]
    [InlineData("""{ "x": { "type": "package" } }""")]
    public void ADamagedListOfDependenciesFails(string libraries)
    {
        SampleManifests.WriteApplication(_folder);
        _folder.Write("App.deps.json", $$"""{ "runtimeTarget": { "name": "net" }, "targets": { "net": { "x/1": {} } }, "libraries": {{libraries}} }""");

        Assert.Contains("cannot be read", Assert.Throws<CollectionException>(Collect).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Added.dll")]
    [InlineData("plugins/Added.dll")]
    [InlineData("libadded.so.1.2")]
    [InlineData("Tool.exe")]
    public void ALibraryAddedAfterThePublishIsUnidentified(string path)
    {
        SampleManifests.WriteApplication(_folder);
        _folder.Write(path);

        Assert.Contains(GetUnidentified(Collect()), x => x.BomRef == $"file:{path}");
    }

    [Fact]
    public void ALibraryLinkedToAMissingFileIsUnidentifiedAndHasNoHash()
    {
        SkipOnWindows();
        SampleManifests.WriteApplication(_folder);
        CreateBrokenLink("libadded.so.1");

        var component = Assert.Single(GetUnidentified(Collect()), x => x.BomRef == "file:libadded.so.1");

        Assert.Null(component.Hashes);
    }

    [Fact]
    public void AnotherLinkToAMissingFileIsLeftOut()
    {
        SkipOnWindows();
        SampleManifests.WriteApplication(_folder);
        CreateBrokenLink("current");

        Assert.DoesNotContain(GetUnidentified(Collect()), x => x.BomRef == "file:current");
    }

    [Fact]
    public void ALibraryLinkedToItselfIsUnidentifiedAndHasNoHash()
    {
        SkipOnWindows();
        SampleManifests.WriteApplication(_folder);
        File.CreateSymbolicLink(_folder.GetPath("libadded.so.1"), "libadded.so.1");
        File.CreateSymbolicLink(_folder.GetPath("current"), "current");

        var bom = Collect();

        Assert.Equal(["file:Copied.dll", "file:libadded.so.1"], GetUnidentified(bom).Select(x => x.BomRef));
        Assert.Null(GetUnidentified(bom)[1].Hashes);
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("../plugins/../plugins")]
    [InlineData(null)]
    public void ALinkToAContainingDirectoryIsNotFollowed(string? target)
    {
        SkipOnWindows();
        SampleManifests.WriteApplication(_folder);
        _folder.Write("plugins/Added.dll");
        Directory.CreateSymbolicLink(_folder.GetPath("plugins/loop"), target ?? _folder.Directory.FullName);

        Assert.Equal(["file:Copied.dll", "file:plugins/Added.dll"], GetUnidentified(Collect()).Select(x => x.BomRef));
    }

    // Each link doubles the paths at every level, so without a check this never ends
    [Fact(Timeout = 60_000)]
    public async Task SeveralLinksToAContainingDirectoryAreNotFollowed()
    {
        SkipOnWindows();
        SampleManifests.WriteApplication(_folder);
        Directory.CreateSymbolicLink(_folder.GetPath("first"), ".");
        Directory.CreateSymbolicLink(_folder.GetPath("second"), ".");

        var bom = await Task.Run(Collect, TestContext.Current.CancellationToken);

        Assert.Equal(["file:Copied.dll"], GetUnidentified(bom).Select(x => x.BomRef));
    }

    [Fact]
    public void ALoopThroughTwoDirectoriesIsFollowedOnce()
    {
        SkipOnWindows();
        SampleManifests.WriteApplication(_folder);
        _folder.Write("a/A.dll");
        _folder.Write("b/B.dll");
        Directory.CreateSymbolicLink(_folder.GetPath("a/b"), "../b");
        Directory.CreateSymbolicLink(_folder.GetPath("b/a"), "../a");

        Assert.Equal(
            ["file:Copied.dll", "file:a/A.dll", "file:a/b/B.dll", "file:b/B.dll", "file:b/a/A.dll"],
            GetUnidentified(Collect()).Select(x => x.BomRef));
    }

    [Fact]
    public void EveryLinkToTheSameDirectoryIsFollowed()
    {
        SkipOnWindows();
        SampleManifests.WriteApplication(_folder);
        _folder.Write("real/Added.dll");
        Directory.CreateSymbolicLink(_folder.GetPath("first"), "real");
        Directory.CreateSymbolicLink(_folder.GetPath("second"), "first");

        Assert.Equal(
            ["file:Copied.dll", "file:first/Added.dll", "file:real/Added.dll", "file:second/Added.dll"],
            GetUnidentified(Collect()).Select(x => x.BomRef));
    }

    [Fact]
    public void AnApplicationBehindALinkToAnotherFolderIsCollected()
    {
        SkipOnWindows();
        SampleManifests.WriteApplication(_folder, "publish/");
        SampleManifests.WriteApplication(_folder, "other/");
        _folder.Write("other/App.deps.json", SampleManifests.Dependencies.Replace("13.0.3", "13.0.4", StringComparison.Ordinal));
        Directory.CreateSymbolicLink(_folder.GetPath("publish/linked"), "../other");

        var bom = Collect("publish");

        Assert.Contains(bom.Components, x => x.Purl == "pkg:nuget/Contoso.Json@13.0.3");
        Assert.Contains(bom.Components, x => x.Purl == "pkg:nuget/Contoso.Json@13.0.4");
        Assert.Equal(["file:Copied.dll", "file:linked/Copied.dll"], GetUnidentified(bom).Select(x => x.BomRef));
    }

    [Fact]
    public void ALinkToTheParentOfTheFolderListsOnlyWhatIsOutside()
    {
        SkipOnWindows();
        SampleManifests.WriteApplication(_folder, "publish/");
        _folder.Write("Outside.dll");
        Directory.CreateSymbolicLink(_folder.GetPath("publish/up"), "..");

        Assert.Equal(["file:Copied.dll", "file:up/Outside.dll"], GetUnidentified(Collect("publish")).Select(x => x.BomRef));
    }

    [Fact]
    public void ALoopIsFoundWhenTheFolderIsALink()
    {
        SkipOnWindows();
        SampleManifests.WriteApplication(_folder, "releases/1/");
        _folder.Write("releases/1/plugins/Added.dll");
        Directory.CreateSymbolicLink(_folder.GetPath("releases/1/plugins/loop"), "../../1");
        Directory.CreateSymbolicLink(_folder.GetPath("current"), "releases/1");

        Assert.Equal(["file:Copied.dll", "file:plugins/Added.dll"], GetUnidentified(Collect("current")).Select(x => x.BomRef));
    }

    [Fact]
    public void AFileLinkBehindADirectoryLinkIsReadFromTheRealDirectory()
    {
        SkipOnWindows();
        SampleManifests.WriteApplication(_folder, "publish/");
        _folder.Write("shared/files/tool", "\u007fELF"u8.ToArray());
        Directory.CreateDirectory(_folder.GetPath("shared/links"));
        File.CreateSymbolicLink(_folder.GetPath("shared/links/tool"), "../files/tool");
        Directory.CreateSymbolicLink(_folder.GetPath("publish/linked"), "../shared/links");

        var component = Assert.Single(GetUnidentified(Collect("publish")), x => x.BomRef == "file:linked/tool");

        Assert.NotNull(component.Hashes);
    }

    [Fact]
    public void ALibraryInAVeryDeepFolderIsUnidentified()
    {
        SkipOnWindows();
        SampleManifests.WriteApplication(_folder);
        var path = string.Concat(Enumerable.Repeat("d/", 900)) + "Added.dll";
        _folder.Write(path);
        Directory.CreateSymbolicLink(_folder.GetPath("d/d/d/loop"), "../..");

        Assert.Equal(["file:Copied.dll", $"file:{path}"], GetUnidentified(Collect()).Select(x => x.BomRef));
    }

    // Linux refuses a path with more than 40 links
    [Fact]
    public void ALibraryBehindManyLinksIsUnidentified()
    {
        SkipOnWindows();
        const int Count = 45;
        SampleManifests.WriteApplication(_folder, "publish/");
        _folder.Write($"{Count}/Added.dll");
        for (var i = 0; i < Count; i++)
        {
            Directory.CreateDirectory(_folder.GetPath($"{i}"));
            Directory.CreateSymbolicLink(_folder.GetPath($"{i}/n"), $"../{i + 1}");
        }

        Directory.CreateSymbolicLink(_folder.GetPath("publish/n"), "../0");

        var path = string.Concat(Enumerable.Repeat("n/", Count + 1)) + "Added.dll";
        Assert.Equal(["file:Copied.dll", $"file:{path}"], GetUnidentified(Collect("publish")).Select(x => x.BomRef));
    }

    [Fact]
    public void ADirectoryThatCannotBeReadFails()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            Assert.Skip("Needs Unix permissions and an account that they apply to");
            return;
        }

        SampleManifests.WriteApplication(_folder);
        _folder.Write("plugins/Added.dll");
        File.SetUnixFileMode(_folder.GetPath("plugins"), UnixFileMode.None);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(Collect);
        }
        finally
        {
            File.SetUnixFileMode(_folder.GetPath("plugins"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Theory]
    [InlineData("libadded.so.1")]
    [InlineData("current")]
    public void AFileLinkIntoADirectoryThatCannotBeReadFails(string link)
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            Assert.Skip("Needs Unix permissions and an account that they apply to");
            return;
        }

        SampleManifests.WriteApplication(_folder, "publish/");
        _folder.Write("private/tool");
        File.CreateSymbolicLink(_folder.GetPath($"publish/{link}"), "../private/tool");
        File.SetUnixFileMode(_folder.GetPath("private"), UnixFileMode.None);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => Collect("publish"));
        }
        finally
        {
            File.SetUnixFileMode(_folder.GetPath("private"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void TheOrderOfCreationDoesNotChangeTheFile()
    {
        SkipOnWindows();
        string[] names = ["a", "b", "c", "d", "e"];

        Assert.Equal(Write("first", names), Write("second", names.Reverse()));

        string Write(string folder, IEnumerable<string> order)
        {
            foreach (var name in order)
            {
                _folder.Write($"{folder}/{name}/{name}.dll");
                Directory.CreateSymbolicLink(_folder.GetPath($"{folder}/to-{name}"), name);
            }

            _folder.Write($"{folder}/plugins/Added.dll");
            Directory.CreateSymbolicLink(_folder.GetPath($"{folder}/plugins/loop"), "..");
            SampleManifests.WriteApplication(_folder, $"{folder}/");
            return Serialize(Collect(folder));
        }
    }

    [Theory]
    [InlineData(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' }, true)]
    [InlineData(new byte[] { (byte)'M', (byte)'Z' }, true)]
    [InlineData(new byte[] { 0xCF, 0xFA, 0xED, 0xFE, 0, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 0xCA, 0xFE, 0xBA, 0xBE, 0, 0, 0, 2 }, true)]
    [InlineData(new byte[] { 0xCA, 0xFE, 0xBA, 0xBE, 0, 0, 0, 52 }, false)]
    [InlineData(new byte[] { (byte)'#', (byte)'!' }, false)]
    public void AnAddedProgramIsRecognisedByItsContent(byte[] content, bool isProgram)
    {
        SampleManifests.WriteApplication(_folder);
        _folder.Write("tool", content);

        Assert.Equal(isProgram, GetUnidentified(Collect()).Any(x => x.BomRef == "file:tool"));
    }

    [Fact]
    public void TheHostOfTheApplicationIsNotUnidentified()
    {
        SampleManifests.WriteApplication(_folder);
        _folder.Write("App", "\u007fELF"u8.ToArray());

        Assert.DoesNotContain(GetUnidentified(Collect()), x => x.Name == "App");
    }

    [Fact]
    public void AnAddedLibraryIsUnidentifiedWhenThePackageHasTheSameFileNameElsewhere()
    {
        SampleManifests.WriteApplication(_folder);
        _folder.Write("runtimes/linux-x64/native/libcontoso.so");

        Assert.Contains(GetUnidentified(Collect()), x => x.BomRef == "file:libcontoso.so");
    }

    [Fact]
    public void AnApplicationWithoutItsRuntimeConfigurationFails()
    {
        SampleManifests.WriteApplication(_folder);
        File.Delete(_folder.GetPath("App.runtimeconfig.json"));

        Assert.Throws<CollectionException>(Collect);
    }

    [Fact]
    public void AnApplicationReferencedByAnotherOneIsNotTheSubject()
    {
        SampleManifests.WriteApplication(_folder);
        _folder.Write("Lib.deps.json", """
            {
              "runtimeTarget": { "name": ".NETCoreApp,Version=v11.0" },
              "targets": { ".NETCoreApp,Version=v11.0": { "Lib/1.0.0": { "runtime": { "Lib.dll": {} } } } },
              "libraries": { "Lib/1.0.0": { "type": "project", "serviceable": false, "sha512": "" } }
            }
            """);

        Assert.Equal("App", Collect().Metadata.Component.Name);
    }

    [Fact]
    public void AnOwnProjectThatIsAlsoListedAsAReferenceIsNotUnidentified()
    {
        SampleManifests.WriteApplication(_folder);

        var bom = Collect();

        Assert.DoesNotContain(GetUnidentified(bom), x => x.Name == "Lib.dll");
        Assert.Contains(bom.Components, x => (x.BomRef == "project:Lib@1.0.0") && (x.Purl == null));
    }

    [Fact]
    public void ASharedRuntimeIsListedWithoutAPackageUrl()
    {
        SampleManifests.WriteApplication(_folder);

        var runtime = Assert.Single(Collect().Components, x => x.Name == "Microsoft.NETCore.App");

        Assert.Equal("11.0.0", runtime.Version);
        Assert.Null(runtime.Purl);
        Assert.Contains(runtime.Properties!, x => (x.Name == DotNetCollector.RuntimeProperty) && (x.Value == "shared-minimum"));
    }

    [Fact]
    public void AnIncludedRuntimeHasThePackageUrlOfItsPackage()
    {
        SampleManifests.WriteApplication(_folder);
        _folder.Write("App.deps.json", SampleManifests.SelfContainedDependencies);

        var runtime = Assert.Single(Collect().Components, x => (x.Type == "framework") && (x.Purl != null));

        Assert.Equal("pkg:nuget/Microsoft.NETCore.App.Runtime.linux-x64@11.0.1", runtime.Purl);
    }

    [Fact]
    public void SeveralApplicationsInOneFolderAreAllCollected()
    {
        SampleManifests.WriteApplication(_folder, "first/");
        SampleManifests.WriteApplication(_folder, "second/");
        _folder.Write("second/App.deps.json", SampleManifests.Dependencies.Replace("13.0.3", "13.0.4", StringComparison.Ordinal));

        var bom = Collect();

        Assert.Equal(_folder.Directory.Name, bom.Metadata.Component.Name);
        Assert.Contains(bom.Components, x => x.Purl == "pkg:nuget/Contoso.Json@13.0.3");
        Assert.Contains(bom.Components, x => x.Purl == "pkg:nuget/Contoso.Json@13.0.4");
        Assert.Equal(["file:first/Copied.dll", "file:second/Copied.dll"], GetUnidentified(bom).Select(x => x.BomRef));
    }

    [Fact]
    public void TwoRunsWriteTheSameFile()
    {
        SampleManifests.WriteApplication(_folder);

        Assert.Equal(Serialize(Collect()), Serialize(Collect()));
    }

    [Fact]
    public void TheFileIsValidCycloneDx()
    {
        SampleManifests.WriteApplication(_folder);

        var result = CycloneDX.Json.Validator.Validate(Serialize(Collect()), CycloneDX.SpecificationVersion.v1_6);

        Assert.True(result.Valid, string.Join('\n', result.Messages ?? []));
    }

    [Fact]
    public void AFolderWithoutAnApplicationFails()
    {
        _folder.Write("Some.dll");

        Assert.Throws<CollectionException>(Collect);
    }

    [Fact]
    public void ADamagedManifestFails()
    {
        _folder.Write("App.deps.json", "{ not json");

        Assert.Throws<CollectionException>(Collect);
    }

    // Windows lets only some accounts create links
    private static void SkipOnWindows()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Needs symbolic links, which most accounts cannot create on Windows");
        }
    }

    private void CreateBrokenLink(string path)
    {
        File.CreateSymbolicLink(_folder.GetPath(path), _folder.GetPath("missing"));
    }

    private static List<Component> GetUnidentified(Bom bom)
    {
        return [.. bom.Components.Where(x => x.Properties?.Any(p => p.Name == DotNetCollector.IdentifiedProperty) == true)];
    }

    private static IReadOnlyList<string> GetDependencies(Bom bom, string bomRef)
    {
        return Assert.Single(bom.Dependencies, x => x.Ref == bomRef).DependsOn;
    }

    private static string Serialize(Bom bom)
    {
        return JsonSerializer.Serialize(bom, BomJsonContext.Default.Bom);
    }

    private Bom Collect()
    {
        return DotNetCollector.Collect(_folder.Directory);
    }

    private Bom Collect(string path)
    {
        return DotNetCollector.Collect(new DirectoryInfo(_folder.GetPath(path)));
    }
}
