using System.CommandLine;
using System.Text.Encodings.Web;
using System.Text.Json;
using Yextly.Vardhall.Collector;
using Yextly.Vardhall.Collector.Clusters;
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
var complete = new Command("complete", "Adds the names under which vulnerabilities are published to the SBOM of a container, a server or a cluster") { sbomOption, outputOption };
complete.SetAction(result => Complete(result.GetRequiredValue(sbomOption), result.GetRequiredValue(outputOption)));

// Help and the details of an unexpected error have several lines, the messages of the commands do not
var configuration = new InvocationConfiguration
{
    Output = new PlainTextWriter(Console.Out, keepsLines: true),
    Error = new PlainTextWriter(Console.Error, keepsLines: true),
};
Console.SetOut(new PlainTextWriter(Console.Out, keepsLines: false));
Console.SetError(new PlainTextWriter(Console.Error, keepsLines: false));

return await new RootCommand("Vardhall") { collect, complete, ApisCommand.Create(), ConfigureCommand.Create(), UploadCommand.Create(), LinkCommand.Create(), LinkCommand.CreateUnlink(), RenewCommand.Create(), RetireCommand.Create(), ListCommand.Create(), AffectedCommand.Create() }.Parse(args).InvokeAsync(configuration).ConfigureAwait(false);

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

static int Complete(FileInfo sbom, FileInfo output)
{
    try
    {
        // Read first, because both options can name the same file
        var content = File.ReadAllBytes(sbom.FullName);
        output.Delete();

        var bom = ImageBomCompleter.Read(content);
        var unusable = ImageBomCompleter.RemoveUnusableNames(bom);
        var added = ImageBomCompleter.AddRuntimeNames(bom);
        var cluster = ClusterBomCompleter.AddPublishedNames(bom);
        var sources = ImageBomCompleter.AddSourcePackages(bom);

        using (var stream = output.Create())
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            bom.WriteTo(writer);
        }

        Console.WriteLine($"{added.Count} runtime names added");
        foreach (var purl in added)
        {
            Console.WriteLine($"Added: {purl}");
        }

        if (unusable.Count > 0)
        {
            Console.WriteLine($"{unusable.Count} components are not identified, because their name cannot be the one of a NuGet package, or is too long for Dependency-Track");
        }

        if (cluster != null)
        {
            Console.WriteLine($"{cluster.Added.Count} names of the cluster added");
            foreach (var purl in cluster.Added)
            {
                Console.WriteLine($"Added: {purl}");
            }

            foreach (var purl in cluster.NotTranslated)
            {
                Console.WriteLine($"Not translated, so nothing is found for it: {purl}");
            }
        }

        if (sources.Count > 0)
        {
            Console.WriteLine($"{sources.Count} source packages added");
            Console.WriteLine($"Problems in them are found only with the data of: {string.Join(", ", sources.Select(x => x.Release ?? x.Distribution).Distinct().Order(StringComparer.Ordinal))}");
        }

        return 0;
    }
    catch (Exception ex) when (ex is CollectionException or IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"No SBOM was written. {ex.Message}");
        return 1;
    }
}
