using System.Text.Json;

namespace Yextly.Vardhall.Collector.DotNet;

internal static class RuntimeConfiguration
{
    private static readonly JsonDocumentOptions _options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>
    /// Reads the shared frameworks an application asks for. Empty when it carries its own runtime.
    /// </summary>
    public static IReadOnlyList<SharedFramework> ReadSharedFrameworks(byte[] runtimeConfigurationJson)
    {
        using var document = JsonDocument.Parse(Utf8Text.WithoutByteOrderMark(runtimeConfigurationJson), _options);

        if (!document.RootElement.TryGetProperty("runtimeOptions", out var runtimeOptions))
        {
            return [];
        }

        var frameworks = new List<SharedFramework>();
        if (runtimeOptions.TryGetProperty("framework", out var single))
        {
            frameworks.Add(Read(single));
        }

        if (runtimeOptions.TryGetProperty("frameworks", out var several))
        {
            frameworks.AddRange(several.EnumerateArray().Select(Read));
        }

        return frameworks;
    }

    private static SharedFramework Read(JsonElement element)
    {
        return new SharedFramework
        {
            Name = element.GetProperty("name").GetString()!,
            MinimumVersion = element.GetProperty("version").GetString()!,
        };
    }
}
