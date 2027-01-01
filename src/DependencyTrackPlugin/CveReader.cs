using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.DependencyTrackPlugin;

/// <summary>What Dependency-Track knows about a CVE number.</summary>
/// <param name="IsExploited">Null when nobody knows.</param>
/// <param name="Likelihood">Null when there is none.</param>
internal readonly record struct CveFacts(bool? IsExploited, double? Likelihood);

/// <summary>
/// Whether attackers use the vulnerabilities that have only the number of a Linux distribution, and how likely that is. Dependency-Track 5.2.3 does not
/// connect UBUNTU-CVE-2026-1 to CVE-2026-1, so for the first one it always says "no", and has no likelihood.
/// </summary>
/// <remarks>It has no list with both values, so each CVE number is a small request.</remarks>
internal sealed class CveReader(DependencyTrackClient client, TimeProvider clock, ILogger<CveReader> logger)
{
    /// <summary>Dependency-Track reads both lists once a day.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    /// <summary>How long an old answer helps when Dependency-Track does not answer. That attackers use it is never forgotten.</summary>
    public static readonly TimeSpan MaximumAge = TimeSpan.FromDays(1);

    private const int SimultaneousRequests = 4;

    // One number can have a problem of its own. With more, the others would fail too, and each can take long
    private const int MaximumFailures = 3;

    private readonly ConcurrentDictionary<string, (CveFacts Facts, bool KnowsExploited, DateTimeOffset ReadAt)> _known = new(StringComparer.Ordinal);

    /// <param name="findings">What Dependency-Track found.</param>
    /// <param name="knowsExploited">Whether it has the list of what attackers use. Null when it did not answer, and then only what is known already counts.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    /// <returns>The answers by CVE number, and whether nothing is missing because of a failure. A number that Dependency-Track does not have is missing too.</returns>
    public async Task<(IReadOnlyDictionary<string, CveFacts> Answers, bool IsComplete)> ReadAsync(IReadOnlyCollection<Finding> findings, bool? knowsExploited, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(findings);

        var result = new ConcurrentDictionary<string, CveFacts>(FindLinked(findings), StringComparer.Ordinal);
        var numbers = findings.Select(x => x.Vulnerability.UnlinkedCve).OfType<string>().Where(x => !result.ContainsKey(x)).ToHashSet(StringComparer.Ordinal);
        foreach (var unused in _known.Where(x => !numbers.Contains(x.Key)))
        {
            _known.TryRemove(unused);
        }

        var failures = knowsExploited == null ? MaximumFailures : 0;
        var isComplete = knowsExploited != null;
        await Parallel.ForEachAsync(numbers, new ParallelOptions { MaxDegreeOfParallelism = SimultaneousRequests, CancellationToken = cancellationToken }, async (number, token) =>
        {
            var hasOld = _known.TryGetValue(number, out var known);
            var age = clock.GetUtcNow() - known.ReadAt;
            // The list was loaded since then, so "nobody knows" has an answer now
            var isNewList = (knowsExploited == true) && !known.KnowsExploited;
            if (!hasOld || (age >= Lifetime) || isNewList)
            {
                try
                {
                    if (Volatile.Read(ref failures) < MaximumFailures)
                    {
                        var facts = await ReadOneAsync(number, knowsExploited == true, token).ConfigureAwait(false);
                        // Without the list, the record cannot take back what it said with it
                        known = (facts.IsExploited == null && known.Facts.IsExploited == true && knowsExploited != true ? facts with { IsExploited = true } : facts, knowsExploited == true, clock.GetUtcNow());
                        _known[number] = known;
                        (hasOld, age, isNewList) = (true, TimeSpan.Zero, false);
                    }
                }
                catch (HubException ex)
                {
                    Interlocked.Increment(ref failures);
                    Log.PartlyRead(logger, DependencyTrackConnection.Redact(ex.Message));
                }
            }

            var isUsable = hasOld && ((age < MaximumAge) || (known.Facts.IsExploited == true));
            if (!isUsable || (isNewList && (known.Facts.IsExploited != true)))
            {
                Volatile.Write(ref isComplete, false);
            }

            if (isUsable && (known.Facts != default))
            {
                result[number] = known.Facts;
            }
        }).ConfigureAwait(false);
        return (result, isComplete);
    }

    // Another source found the same problem, and Dependency-Track knows its CVE number
    private static IEnumerable<KeyValuePair<string, CveFacts>> FindLinked(IEnumerable<Finding> findings) =>
        findings.Select(x => x.Vulnerability)
            .Where(x => (x.UnlinkedCve == null) && (x.IsExploited != null) && Vulnerability.IsCve(x.Id) && (Vulnerability.ChooseIds(x.Names).Count == 1))
            .GroupBy(x => x.Id, StringComparer.Ordinal)
            .Select(x => KeyValuePair.Create(x.Key, new CveFacts(x.Any(y => y.IsExploited == true), x.Max(y => y.Likelihood))));

    private async Task<CveFacts> ReadOneAsync(string number, bool knowsExploited, CancellationToken cancellationToken)
    {
        try
        {
            var (body, _) = await client.SendAsync(HttpMethod.Get, $"/v1/vulnerability/source/NVD/vuln/{Uri.EscapeDataString(number)}", null, cancellationToken).ConfigureAwait(false);
            if (body is not JsonObject record || (DependencyTrackClient.GetText(record, "vulnId") == null))
            {
                throw new HubException($"The answer about {number} has not the expected content. Is this Dependency-Track 5?");
            }

            var (isExploited, likelihood) = FindingReader.ReadThreat(record);
            return new CveFacts(isExploited == true || knowsExploited ? isExploited : null, likelihood);
        }
        catch (HubException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            // Dependency-Track does not have the CVE number
            return default;
        }
    }
}
