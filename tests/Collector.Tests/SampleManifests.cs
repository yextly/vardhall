namespace Yextly.Vardhall.Collector.Tests;

internal static class SampleManifests
{
    public const string Dependencies = """
        {
          "runtimeTarget": { "name": ".NETCoreApp,Version=v11.0/linux-x64" },
          "targets": {
            ".NETCoreApp,Version=v11.0/linux-x64": {
              "App/1.2.3": {
                "dependencies": { "Lib": "1.0.0", "Contoso.Json": "13.0.3", "Lib.Reference": "1.0.0.0", "Copied": "2.0.0.0" },
                "runtime": { "App.dll": {} }
              },
              "Contoso.Json/13.0.3": {
                "dependencies": { "Contoso.Native": "4.5.6-beta+7" },
                "runtime": { "lib/net11.0/Contoso.Json.dll": { "assemblyVersion": "13.0.0.0", "fileVersion": "13.0.3.27908" } },
                "resources": { "lib/net11.0/it/Contoso.Json.resources.dll": { "locale": "it" } }
              },
              "Contoso.Native/4.5.6-beta+7": {
                "native": { "runtimes/linux-x64/native/libcontoso.so": { "fileVersion": "0.0.0.0" } }
              },
              "Lib/1.0.0": { "runtime": { "Lib.dll": {} } },
              "Lib.Reference/1.0.0.0": { "runtime": { "Lib.dll": { "assemblyVersion": "1.0.0.0", "fileVersion": "1.0.0.0" } } },
              "Copied/2.0.0.0": { "runtime": { "Copied.dll": { "assemblyVersion": "2.0.0.0", "fileVersion": "2.1.35.0" } } }
            }
          },
          "libraries": {
            "App/1.2.3": { "type": "project", "serviceable": false, "sha512": "" },
            "Contoso.Json/13.0.3": { "type": "package", "serviceable": true, "sha512": "sha512-AA==", "path": "contoso.json/13.0.3" },
            "Contoso.Native/4.5.6-beta+7": { "type": "package", "serviceable": true, "sha512": "sha512-AA==", "path": "contoso.native/4.5.6-beta" },
            "Lib/1.0.0": { "type": "project", "serviceable": false, "sha512": "" },
            "Lib.Reference/1.0.0.0": { "type": "reference", "serviceable": false, "sha512": "" },
            "Copied/2.0.0.0": { "type": "reference", "serviceable": false, "sha512": "" }
          }
        }
        """;

    public const string SharedRuntime = """
        {
          "runtimeOptions": {
            "tfm": "net11.0",
            "frameworks": [
              { "name": "Microsoft.NETCore.App", "version": "11.0.0" },
              { "name": "Microsoft.AspNetCore.App", "version": "11.0.0" }
            ]
          }
        }
        """;

    public static readonly string SelfContainedDependencies = Dependencies
        .Replace("\"App/1.2.3\": {\n        \"dependencies\": {", "\"App/1.2.3\": {\n        \"dependencies\": { \"runtimepack.Microsoft.NETCore.App.Runtime.linux-x64\": \"11.0.1\",", StringComparison.Ordinal)
        .Replace("\"Lib/1.0.0\": { \"runtime\"", "\"runtimepack.Microsoft.NETCore.App.Runtime.linux-x64/11.0.1\": { \"runtime\": { \"System.Runtime.dll\": {} } }, \"Lib/1.0.0\": { \"runtime\"", StringComparison.Ordinal)
        .Replace("\"Lib/1.0.0\": { \"type\"", "\"runtimepack.Microsoft.NETCore.App.Runtime.linux-x64/11.0.1\": { \"type\": \"runtimepack\", \"serviceable\": false, \"sha512\": \"\" }, \"Lib/1.0.0\": { \"type\"", StringComparison.Ordinal);

    public static void WriteApplication(TemporaryFolder folder, string prefix = "")
    {
        folder.Write(prefix + "App.deps.json", Dependencies);
        folder.Write(prefix + "App.runtimeconfig.json", SharedRuntime);

        foreach (var file in (string[])["App", "App.dll", "Contoso.Json.dll", "it/Contoso.Json.resources.dll", "libcontoso.so", "Lib.dll", "Copied.dll"])
        {
            folder.Write(prefix + file);
        }
    }
}
