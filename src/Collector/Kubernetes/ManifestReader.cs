using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Yextly.Vardhall.Collector.Kubernetes;

/// <summary>Finds which APIs a rendered chart uses. It reads only what each object says about itself, and keeps none of the rest.</summary>
internal static partial class ManifestReader
{
    // Deeper than any real object. Without a limit, a broken file could end the process
    private const int MaximumDepth = 100;

    /// <returns>Each API once, sorted.</returns>
    public static IReadOnlyList<KubernetesApi> Read(TextReader manifests)
    {
        ArgumentNullException.ThrowIfNull(manifests);

        var result = new HashSet<KubernetesApi>();
        try
        {
            var parser = new Parser(new Scanner(manifests, skipComments: true));
            parser.Consume<StreamStart>();
            while (!parser.Accept<StreamEnd>(out _))
            {
                var start = parser.Consume<DocumentStart>();
                ReadDocument(parser, start.Start.Line, result);
                parser.Consume<DocumentEnd>();
            }
        }
        catch (YamlException ex)
        {
            throw new CollectionException($"Line {ex.Start.Line} is not valid YAML: {ex.Message} Is it the output of helm template, and not the chart itself?", ex);
        }
        // YamlDotNet refuses some damaged files with these instead
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            throw new CollectionException($"It is not valid YAML: {ex.Message}", ex);
        }

        return result.Count > 0
            ? [.. result.OrderBy(x => x.Group, StringComparer.Ordinal).ThenBy(x => x.Kind, StringComparer.Ordinal).ThenBy(x => x.Version, StringComparer.Ordinal)]
            : throw new CollectionException("There is no Kubernetes object in it.");
    }

    private static void ReadDocument(Parser parser, long line, HashSet<KubernetesApi> result)
    {
        // A template whose condition is false leaves an empty document
        if (parser.Accept<Scalar>(out var scalar) && scalar.IsPlainImplicit && (scalar.Value is "" or "~" or "null"))
        {
            parser.MoveNext();
            return;
        }

        if (ReadObject(parser, line, result, 0) is { } problem)
        {
            throw new CollectionException(problem);
        }
    }

    /// <returns>Why it is not a Kubernetes object. Null when it is one.</returns>
    private static string? ReadObject(Parser parser, long line, HashSet<KubernetesApi> result, int depth)
    {
        if ((depth > MaximumDepth) || !parser.TryConsume<MappingStart>(out _))
        {
            parser.SkipThisAndNestedEvents();
            return $"What starts at line {line} is not a Kubernetes object.";
        }

        string? apiVersion = null;
        string? kind = null;
        string? problemOfItems = null;
        var items = new HashSet<KubernetesApi>();

        while (!parser.TryConsume<MappingEnd>(out _))
        {
            var key = parser.TryConsume<Scalar>(out var name) ? name.Value : null;
            if (key == null)
            {
                parser.SkipThisAndNestedEvents();
            }

            switch (key)
            {
                case "apiVersion" when parser.TryConsume<Scalar>(out var value):
                    apiVersion = value.Value;
                    break;
                case "kind" when parser.TryConsume<Scalar>(out var value):
                    kind = value.Value;
                    break;
                // Decided at the end, because the kind can come after the items
                case "items" when parser.TryConsume<SequenceStart>(out _):
                    problemOfItems = ReadItems(parser, items, depth);
                    break;
                default:
                    parser.SkipThisAndNestedEvents();
                    break;
            }
        }

        // Only a wrapper around other objects. Kubernetes never stores it
        if ((apiVersion, kind) is ("v1", "List"))
        {
            result.UnionWith(items);
            return problemOfItems;
        }

        // Left out, it would look as if the chart did not use this API
        if ((apiVersion == null) || (kind == null) || (ApiVersion().Match(apiVersion) is not { Success: true } match) || !Kind().IsMatch(kind))
        {
            return $"The object that starts at line {line} has no valid apiVersion and kind.";
        }

        result.Add(new KubernetesApi(match.Groups["group"].Value, match.Groups["version"].Value, kind));
        return null;
    }

    // Any object can have a field with this name. So a problem counts only when they turn out to be the items of a list
    private static string? ReadItems(Parser parser, HashSet<KubernetesApi> items, int depth)
    {
        string? problem = null;
        while (!parser.TryConsume<SequenceEnd>(out _))
        {
            problem = ReadObject(parser, parser.Current!.Start.Line, items, depth + 1) ?? problem;
        }

        return problem;
    }

    [GeneratedRegex(@"\A((?<group>[a-z0-9]([a-z0-9.-]*[a-z0-9])?)/)?(?<version>[a-z0-9]([a-z0-9-]*[a-z0-9])?)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ApiVersion();

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Kind();
}
