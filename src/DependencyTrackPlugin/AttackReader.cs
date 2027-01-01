using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.DependencyTrackPlugin;

/// <summary>
/// Whether attackers use the vulnerabilities that have only the number of a Linux distribution. Dependency-Track 5.2.3 does not connect UBUNTU-CVE-2026-1
/// to CVE-2026-1, so it always says "no" for the first one.
/// </summary>
/// <remarks>It has no list of all of them, so each CVE number is a small request.</remarks>
internal sealed class AttackReader(DependencyTrackClient client, TimeProvider clock, ILogger<AttackReader> logger)
{
    /// <summary>Dependency-Track reads the list once a day.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    /// <summary>How long an old "no" helps when Dependency-Track does not answer. A "yes" always does.</summary>
    public static readonly TimeSpan MaximumAge = TimeSpan.FromDays(1);

    private const int SimultaneousRequests = 4;

    // One number can have a problem of its own. With more, the others would fail too, and each can take long
    private const int MaximumFailures = 3;

    private readonly ConcurrentDictionary<string, (bool? IsExploited, DateTimeOffset ReadAt)> _known = new(StringComparer.Ordinal);

    /// <param name="findings">What Dependency-Track found.</param>
    /// <param name="canAsk">False when only what is known already counts.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    /// <returns>The answers by CVE number, and whether nothing is missing because of a failure. A number that Dependency-Track does not have is missing too.</returns>
    public async Task<(IReadOnlyDictionary<string, bool> Answers, bool IsComplete)> ReadAsync(IReadOnlyCollection<Finding> findings, bool canAsk, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(findings);

        var result = new ConcurrentDictionary<string, bool>(FindLinked(findings), StringComparer.Ordinal);
        var numbers = findings.Where(x => x.Vulnerability.IsExploited != true).Select(x => x.Vulnerability.UnlinkedCve).OfType<string>().Where(x => !result.ContainsKey(x)).ToHashSet(StringComparer.Ordinal);
        foreach (var unused in _known.Where(x => !numbers.Contains(x.Key)))
        {
            _known.TryRemove(unused);
        }

        var failures = canAsk ? 0 : MaximumFailures;
        var isComplete = true;
        await Parallel.ForEachAsync(numbers, new ParallelOptions { MaxDegreeOfParallelism = SimultaneousRequests, CancellationToken = cancellationToken }, async (number, token) =>
        {
            var hasOld = _known.TryGetValue(number, out var known);
            var age = clock.GetUtcNow() - known.ReadAt;
            if (!hasOld || (age >= Lifetime))
            {
                try
                {
                    if (Volatile.Read(ref failures) < MaximumFailures)
                    {
                        known = (await ReadOneAsync(number, token).ConfigureAwait(false), clock.GetUtcNow());
                        _known[number] = known;
                        (hasOld, age) = (true, TimeSpan.Zero);
                    }
                }
                catch (HubException ex)
                {
                    Interlocked.Increment(ref failures);
                    Log.PartlyRead(logger, DependencyTrackConnection.Redact(ex.Message));
                }
            }

            if (!hasOld || ((age >= MaximumAge) && (known.IsExploited != true)))
            {
                Volatile.Write(ref isComplete, false);
            }
            else if (known.IsExploited is { } isExploited)
            {
                result[number] = isExploited;
            }
        }).ConfigureAwait(false);
        return (result, isComplete);
    }

    // Another source found the same problem, and Dependency-Track knows its CVE number
    private static IEnumerable<KeyValuePair<string, bool>> FindLinked(IEnumerable<Finding> findings) =>
        findings.Select(x => x.Vulnerability)
            .Where(x => (x.UnlinkedCve == null) && (x.IsExploited != null) && Vulnerability.IsCve(x.Id) && (Vulnerability.ChooseIds(x.Names).Count == 1))
            .GroupBy(x => x.Id, StringComparer.Ordinal)
            .Select(x => KeyValuePair.Create(x.Key, x.Any(y => y.IsExploited == true)));

    // Null when Dependency-Track does not have the CVE number
    private async Task<bool?> ReadOneAsync(string number, CancellationToken cancellationToken)
    {
        try
        {
            var (body, _) = await client.SendAsync(HttpMethod.Get, $"/v2/vulns/NVD/{Uri.EscapeDataString(number)}/kev-assertions", null, cancellationToken).ConfigureAwait(false);
            return (body as JsonObject)?["items"] is JsonArray items ? items.Count > 0 : throw new HubException("The answer about attackers has not the expected content. Is this Dependency-Track 5?");
        }
        catch (HubException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }
}
