using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.DependencyTrackPlugin;

/// <summary>
/// Finds out whether a vulnerability is only in the previews of a version. NVD lists 11.0.0-rc.1 as version 11.0.0 with an addition, and
/// Dependency-Track compares without the addition, so it reports the final version too.
/// </summary>
/// <remarks>Only for the runtimes of .NET in their first final version, because each question is a request.</remarks>
internal sealed partial class PreviewReader(DependencyTrackClient client, TimeProvider clock, ILogger<PreviewReader> logger)
{
    /// <summary>NVD changes its entries, and Dependency-Track reads them once a day.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private const int SimultaneousRequests = 4;

    private readonly ConcurrentDictionary<string, (IReadOnlyList<JsonObject> Entries, DateTimeOffset ReadAt)> _known = new(StringComparer.Ordinal);

    /// <returns>The answer for each finding that somebody looked at. The others are missing.</returns>
    public async Task<IReadOnlyDictionary<(string Vulnerability, string Cpe), bool>> ReadAsync(IEnumerable<Finding> findings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(findings);

        var result = new ConcurrentDictionary<(string Vulnerability, string Cpe), bool>();
        var questions = findings.Where(IsCandidate).GroupBy(x => x.Vulnerability.Name, x => x.Cpe!, StringComparer.Ordinal);
        await Parallel.ForEachAsync(questions, new ParallelOptions { MaxDegreeOfParallelism = SimultaneousRequests, CancellationToken = cancellationToken }, async (question, token) =>
        {
            if (await TryReadEntriesAsync(question.Key, token).ConfigureAwait(false) is { } entries)
            {
                foreach (var cpe in question.Distinct(StringComparer.Ordinal))
                {
                    result[(question.Key, cpe)] = HasOnlyPreviews(entries, cpe);
                }
            }
        }).ConfigureAwait(false);
        return result;
    }

    public static bool IsCandidate(Finding finding) => (finding.Vulnerability.Source == "NVD") && (finding.Cpe != null) && FirstFinal().IsMatch(finding.Cpe);

    /// <param name="entries">What the vulnerability affects.</param>
    /// <param name="cpe">The installed product, in a final version.</param>
    /// <returns>False also when an entry cannot be understood.</returns>
    public static bool HasOnlyPreviews(IReadOnlyList<JsonObject> entries, string cpe)
    {
        var installed = Split(cpe);
        if ((installed.Length < 7) || !TryParse(installed[5], out var version))
        {
            return false;
        }

        var hasPreview = false;
        foreach (var entry in entries)
        {
            // A package URL is no entry of NVD, so another source has an opinion too
            if ((GetText(entry, "identityType") != "CPE") || (Split(GetText(entry, "identity") ?? "") is not { Length: >= 7 } affected))
            {
                return false;
            }

            if ((affected[3] != installed[3]) || (affected[4] != installed[4]))
            {
                continue;
            }

            if (GetText(entry, "versionType") == "RANGE")
            {
                if (CanContain(entry, version))
                {
                    return false;
                }
            }
            else if (!TryParse(affected[5], out var exact))
            {
                return false;
            }
            else if (exact == version)
            {
                if (!Preview().IsMatch(affected[6]))
                {
                    return false;
                }

                hasPreview = true;
            }
        }

        return hasPreview;
    }

    private static bool CanContain(JsonObject range, Version version)
    {
        // A limit that is no version excludes nothing
        bool IsOutside(string name, Func<int, bool> isOutside) => TryParse(GetText(range, name), out var limit) && isOutside(version.CompareTo(limit));

        return !(IsOutside("versionStartIncluding", x => x < 0)
            || IsOutside("versionStartExcluding", x => x <= 0)
            || IsOutside("versionEndIncluding", x => x > 0)
            || IsOutside("versionEndExcluding", x => x >= 0));
    }

    // 11.0 and 11.0.0.0 are 11.0.0. For the type they are not
    private static bool TryParse(string? text, [NotNullWhen(true)] out Version? version)
    {
        version = Version.TryParse(text, out var parsed) ? new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0)) : null;
        return version != null;
    }

    private async Task<IReadOnlyList<JsonObject>?> TryReadEntriesAsync(string number, CancellationToken cancellationToken)
    {
        if (_known.TryGetValue(number, out var known) && (clock.GetUtcNow() - known.ReadAt < Lifetime))
        {
            return known.Entries;
        }

        try
        {
            var (body, _) = await client.SendAsync(HttpMethod.Get, string.Create(CultureInfo.InvariantCulture, $"/v1/vulnerability/source/NVD/vuln/{Uri.EscapeDataString(number)}"), null, cancellationToken).ConfigureAwait(false);
            if (body?["affectedComponents"] is not JsonArray items)
            {
                return null;
            }

            List<JsonObject> entries = [.. items.OfType<JsonObject>()];
            _known[number] = (entries, clock.GetUtcNow());
            return entries;
        }
        catch (HubException ex)
        {
            // The finding is still true without it, and stays open
            Log.PartlyRead(logger, DependencyTrackConnection.Redact(ex.Message));
            return null;
        }
    }

    private static string? GetText(JsonObject node, string name) => DependencyTrackClient.GetText(node, name);

    // A colon inside a part is written as "\:"
    private static string[] Split(string cpe) => Separator().Split(cpe);

    [GeneratedRegex(@"\Acpe:2\.3:a:microsoft:(\.net|\.net_core|asp\.net_core):\d+\.\d+\.0:[*-]:", RegexOptions.CultureInvariant)]
    private static partial Regex FirstFinal();

    [GeneratedRegex(@"\A(preview|rc)[\d._-]*\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Preview();

    [GeneratedRegex(@"(?<!\\):", RegexOptions.CultureInvariant)]
    private static partial Regex Separator();
}
