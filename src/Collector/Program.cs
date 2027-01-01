using System.CommandLine;
using System.Text.Json;
using Yextly.Vardhall.Collector;
using Yextly.Vardhall.Collector.CycloneDx;
using Yextly.Vardhall.Collector.DotNet;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Images;
using Yextly.Vardhall.Collector.Kubernetes;
using Yextly.Vardhall.Collector.Settings;
using Yextly.Vardhall.Collector.Uploads;
using Yextly.Vardhall.Collector.Vulnerabilities;

var folderOption = new Option<DirectoryInfo>("--dotnet")
{
    Description = "The output folder of dotnet publish",
    Required = true,
};
var outputOption = new Option<FileInfo>("--out")
{
    Description = "The CycloneDX file to write",
    Required = true,
};

var collect = new Command("collect", "Writes the SBOM of a published application") { folderOption, outputOption };
collect.SetAction(result => Collect(result.GetRequiredValue(folderOption), result.GetRequiredValue(outputOption)));

var sbomOption = new Option<FileInfo>("--sbom")
{
    Description = "The CycloneDX file that Syft or Trivy wrote",
    Required = true,
};
var rootOption = new Option<DirectoryInfo>("--root")
{
    Description = "The folder with the files of the server, such as /. Only to read the Ubuntu release of the snaps in it",
}.AcceptExistingOnly();
var enrich = new Command("enrich", "Adds the names under which vulnerabilities are published to the SBOM of a container, a server or a cluster") { sbomOption, outputOption, rootOption };
enrich.SetAction(result => Enrich(result.GetRequiredValue(sbomOption), result.GetRequiredValue(outputOption), result.GetValue(rootOption)));

// Help and the details of an unexpected error have several lines, the messages of the commands do not
var configuration = new InvocationConfiguration
{
    Output = new PlainTextWriter(Console.Out, keepsLines: true),
    Error = new PlainTextWriter(Console.Error, keepsLines: true),
};
Console.SetOut(new PlainTextWriter(Console.Out, keepsLines: false));
Console.SetError(new PlainTextWriter(Console.Error, keepsLines: false));

return await new RootCommand("Vardhall") { collect, enrich, ApisCommand.Create(), ConfigureCommand.Create(), UploadCommand.Create(), LinkCommand.Create(), LinkCommand.CreateUnlink(), RenewCommand.Create(), RetireCommand.Create(), ListCommand.Create(), AffectedCommand.Create() }.Parse(args).InvokeAsync(configuration).ConfigureAwait(false);

static int Collect(DirectoryInfo folder, FileInfo output)
{
    try
    {
        // The file of an earlier run must not pass for the result of this one
        output.Delete();

        var bom = DotNetCollector.Collect(folder);
        File.WriteAllBytes(output.FullName, JsonSerializer.SerializeToUtf8Bytes(bom, BomJsonContext.Default.Bom));

        var unidentified = bom.Components
            .Where(x => x.Properties?.Any(p => p.Name == DotNetCollector.IdentifiedProperty) == true)
            .ToList();

        Console.WriteLine($"{bom.Components.Count} components, {unidentified.Count} of them unidentified");
        foreach (var component in unidentified)
        {
            Console.WriteLine($"Unidentified: {component.BomRef["file:".Length..]}");
        }

        return 0;
    }
    catch (Exception ex) when (ex is CollectionException or IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"No SBOM was written. {ex.Message}");
        return 1;
    }
}

static int Enrich(FileInfo sbom, FileInfo output, DirectoryInfo? root)
{
    try
    {
        var content = File.ReadAllBytes(sbom.FullName);
        // The file of an earlier run must not pass for the result of this one. But both options can name the same file, and that one is kept when it cannot be used
        if (!IsCopy(output, content))
        {
            output.Delete();
        }

        var bom = ImageBomEnricher.Read(content);
        var enrichment = SbomEnrichment.Apply(bom, root);

        File.WriteAllBytes(output.FullName, ImageBomEnricher.Write(bom));

        foreach (var line in enrichment.Describe().DefaultIfEmpty("No name was missing"))
        {
            Console.WriteLine(line);
        }

        return 0;
    }
    catch (Exception ex) when (ex is CollectionException or IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"No SBOM was written. {ex.Message}");
        return 1;
    }
}

// By its content, because one file can have many paths. So another file with the same content is kept too. A link is never one: without it, its target is still there
static bool IsCopy(FileInfo file, byte[] content)
{
    try
    {
        return file.Exists && (file.LinkTarget == null) && (file.Length == content.Length) && File.ReadAllBytes(file.FullName).AsSpan().SequenceEqual(content);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        // The SBOM was just read, so this is another file
        return false;
    }
}
