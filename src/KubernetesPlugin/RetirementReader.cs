using System.Text.RegularExpressions;
using Yextly.Vardhall.Collector.Kubernetes;
using Yextly.Vardhall.Plugins.V1;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Yextly.Vardhall.KubernetesPlugin;

/// <summary>Reads the list of Pluto, which says in which release Kubernetes removes a version of an API.</summary>
internal static partial class RetirementReader
{
    // The list also has the APIs of other programs, whose releases have other numbers
    private const string Kubernetes = "k8s";

    /// <exception cref="FormatException">Something in it cannot be read. Then nothing of it is used, because an API that is left out looks like one that stays.</exception>
    public static IReadOnlyList<Retirement> Read(byte[] file)
    {
        try
        {
            using var text = new StreamReader(new MemoryStream(file));
            var parser = new Parser(new Scanner(text, skipComments: true));
            parser.Consume<StreamStart>();
            parser.Consume<DocumentStart>();
            var entries = ReadEntries(parser);

            // Some are there twice. The earlier removal counts, because a warning too early does less harm
            List<Retirement> apis = [.. entries
                .Where(x => x.GetValueOrDefault("component") == Kubernetes)
                .Select(Create)
                .GroupBy(x => x.Id)
                .Select(x => x.MinBy(a => a.Retired == null ? new System.Version(int.MaxValue, 0) : System.Version.Parse(a.Retired.Release))!)];
            return apis.Count > 0 ? apis : throw new FormatException("The list has no API of Kubernetes.");
        }
        catch (YamlException ex)
        {
            throw new FormatException($"Line {ex.Start.Line} of the list cannot be read.", ex);
        }
        // YamlDotNet has no error of its own for some damaged files, such as one with a tag that cannot be
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            throw new FormatException("The list cannot be read.", ex);
        }
    }

    private static List<Dictionary<string, string>> ReadEntries(Parser parser)
    {
        var entries = new List<Dictionary<string, string>>();
        parser.Consume<MappingStart>();
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            if (parser.Consume<Scalar>().Value != "deprecated-versions")
            {
                parser.SkipThisAndNestedEvents();
                continue;
            }

            parser.Consume<SequenceStart>();
            while (!parser.TryConsume<SequenceEnd>(out _))
            {
                entries.Add(ReadEntry(parser));
            }
        }

        return entries;
    }

    private static Dictionary<string, string> ReadEntry(Parser parser)
    {
        var entry = new Dictionary<string, string>(StringComparer.Ordinal);
        parser.Consume<MappingStart>();
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            var key = parser.Consume<Scalar>().Value;
            if (parser.TryConsume<Scalar>(out var value))
            {
                entry[key] = value.Value;
            }
            else
            {
                parser.SkipThisAndNestedEvents();
            }
        }

        return entry;
    }

    private static Retirement Create(Dictionary<string, string> entry)
    {
        var name = Require(entry, "version").Split('/');
        var group = name.Length switch { 1 => "", 2 => name[0], _ => throw new FormatException("An API has a version that is none.") };
        var api = new KubernetesApi(group, name[^1], Require(entry, "kind"));
        var removed = ReadRelease(entry, "removed-in");
        return new Retirement
        {
            Id = api.ToString(),
            Name = api.ToString(),
            Purl = api.Purl,
            Deprecated = ReadRelease(entry, "deprecated-in"),
            Retired = removed,
            Replacement = entry.GetValueOrDefault("replacement-api", ""),
            ReplacementSince = ReadRelease(entry, "replacement-available-in"),
            // The guide has a part for each release that removes something
            Link = removed == null ? "" : $"https://kubernetes.io/docs/reference/using-api/deprecation-guide/#v{removed.Release.Replace('.', '-')}",
        };
    }

    private static string Require(Dictionary<string, string> entry, string key) => entry.GetValueOrDefault(key) is { Length: > 0 } value ? value : throw new FormatException($"An API has no {key}.");

    private static Milestone? ReadRelease(Dictionary<string, string> entry, string key)
    {
        var text = entry.GetValueOrDefault(key, "");
        return text.Length == 0 ? null
            : Release().Match(text) is { Success: true } match ? new Milestone { Release = match.Groups[1].Value }
            : throw new FormatException("A release of Kubernetes is no version.");
    }

    // Kubernetes removes an API only in a release such as 1.25, never in a fix
    [GeneratedRegex(@"^v?([0-9]{1,4}\.[0-9]{1,4})(\.[0-9]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Release();
}
