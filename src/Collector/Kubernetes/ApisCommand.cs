using System.CommandLine;
using System.Text.Json;
using Yextly.Vardhall.Collector.CycloneDx;

namespace Yextly.Vardhall.Collector.Kubernetes;

internal static class ApisCommand
{
    public const int Done = 0;
    public const int Failed = 1;

    public static Command Create()
    {
        var manifests = new Option<FileInfo>("--manifests")
        {
            Description = "The output of helm template",
            Required = true,
        };
        var name = new Option<string>("--name")
        {
            Description = "The name of the chart",
            Required = true,
        };
        var version = new Option<string>("--version")
        {
            Description = "The version of the chart",
            Required = true,
        };
        var output = new Option<FileInfo>("--out")
        {
            Description = "The CycloneDX file to write",
            Required = true,
        };

        var command = new Command("apis", "Writes the SBOM of the Kubernetes APIs that a rendered chart uses") { manifests, name, version, output };
        command.SetAction(result => Run(result.GetRequiredValue(manifests), result.GetRequiredValue(name), result.GetRequiredValue(version), result.GetRequiredValue(output), Console.Out, Console.Error));
        return command;
    }

    /// <param name="manifests">The rendered chart.</param>
    /// <param name="name">The name of the chart.</param>
    /// <param name="version">The version of the chart.</param>
    /// <param name="sbom">The file to write.</param>
    /// <param name="output">Receives the result.</param>
    /// <param name="error">Receives the problems.</param>
    public static int Run(FileInfo manifests, string name, string version, FileInfo sbom, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(manifests);
        ArgumentNullException.ThrowIfNull(sbom);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        try
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(version))
            {
                throw new CollectionException("The name and the version of the chart cannot be empty.");
            }

            // Read first, because both options can name the same file
            var content = File.ReadAllText(manifests.FullName);
            // The file of an earlier run must not pass for the result of this one
            sbom.Delete();

            using var reader = new StringReader(content);
            var apis = ManifestReader.Read(reader);
            var bom = new Bom
            {
                Metadata = new Metadata
                {
                    Component = new Component { Type = "application", BomRef = "chart", Name = name.Trim(), Version = version.Trim() },
                },
                Components = [.. apis.Select(x => x.ToComponent())],
                Dependencies = [],
            };
            File.WriteAllBytes(sbom.FullName, JsonSerializer.SerializeToUtf8Bytes(bom, BomJsonContext.Default.Bom));

            output.WriteLine($"{apis.Count} APIs");
            foreach (var api in apis)
            {
                output.WriteLine(api);
            }

            return Done;
        }
        catch (Exception ex) when (ex is CollectionException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"No SBOM was written. {ex.Message}");
            return Failed;
        }
    }
}
