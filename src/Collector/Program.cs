using System.CommandLine;
using System.Text.Json;
using Vardhall.Collector;
using Vardhall.Collector.CycloneDx;
using Vardhall.Collector.DotNet;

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

return new RootCommand("Vardhall SBOM collector") { collect }.Parse(args).Invoke();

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
