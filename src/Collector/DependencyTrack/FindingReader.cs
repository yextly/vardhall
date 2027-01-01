using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Yextly.Vardhall.Collector.DependencyTrack;

/// <summary>Reads what the hub found in the active builds, and what it could not check there.</summary>
internal static class FindingReader
{
    /// <summary>The start of the names of the policies in config/dependency-track.json that report what was not checked.</summary>
    public const string NotCheckedPolicy = "Not checked:";

    /// <summary>The start of the names of the policies there that report what no source outside can know.</summary>
    public const string NoPublicSourcePolicy = "No public source:";

    /// <remarks>Needs the permission VIEW_VULNERABILITY. Findings that somebody suppressed are left out, as in the hub.</remarks>
    public static Task<IReadOnlyList<Finding>> ReadFindingsAsync(DependencyTrackClient client, CancellationToken cancellationToken)
    {
        // One object for each vulnerability, because its description is repeated in every finding
        var vulnerabilities = new ConcurrentDictionary<string, Vulnerability>(StringComparer.Ordinal);

        return PagedList.ReadAsync(
            client,
            "/v1/finding?showInactive=false&showSuppressed=false",
            x => DependencyTrackClient.GetText(x, "matrix"),
            x => ParseFinding(x, vulnerabilities),
            cancellationToken);
    }

    /// <remarks>Needs the permission VIEW_POLICY_VIOLATION. Empty also when the hub does not have the recommended policies.</remarks>
    public static async Task<IReadOnlyList<UncheckedComponent>> ReadUncheckedAsync(DependencyTrackClient client, CancellationToken cancellationToken)
    {
        // Sorted by the id, because violations of components with the same name and version can change places between two pages.
        // Read once, because the findings wait for it, and are still true without it
        var violations = await PagedList.ReadAsync(client, "/v1/violation?showInactive=false&suppressed=false&sortName=id&sortOrder=asc", x => DependencyTrackClient.GetText(x, "uuid"), ParseViolation, cancellationToken, attempts: 1).ConfigureAwait(false);

        // Several policies can report the same component
        return [.. violations.OfType<UncheckedComponent>().Distinct()];
    }

    private static Finding ParseFinding(JsonNode node, ConcurrentDictionary<string, Vulnerability> known)
    {
        var vulnerability = node["vulnerability"];
        var id = DependencyTrackClient.GetText(vulnerability, "uuid") ?? throw CreateException();

        return new Finding
        {
            Project = GetId(DependencyTrackClient.GetText(node["component"], "project")),
            Component = ComponentName.Parse(node["component"]),
            Cpe = DependencyTrackClient.GetText(node["component"], "cpe"),
            SourcePackage = SourcePackage.Find(DependencyTrackClient.GetText(node["component"], "purl")),
            Vulnerability = known.GetOrAdd(id, _ => ParseVulnerability(vulnerability!)),
            Analyzer = DependencyTrackClient.GetText(node["attribution"], "analyzerIdentity"),
            FoundAt = (node["attribution"]?["attributedOn"] as JsonValue)?.TryGetValue<long>(out var time) == true ? DateTimeOffset.FromUnixTimeMilliseconds(time) : null,
        };
    }

    private static Vulnerability ParseVulnerability(JsonNode node)
    {
        var name = DependencyTrackClient.GetText(node, "vulnId") ?? throw CreateException();
        var aliases = (node["aliases"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .SelectMany(x => x.Where(p => p.Key.EndsWith("Id", StringComparison.Ordinal)).Select(p => DependencyTrackClient.GetText(x, p.Key)))
            .OfType<string>()
            .Where(x => x.Length > 0);
        List<string> names = [.. aliases.Prepend(name).Distinct(StringComparer.OrdinalIgnoreCase)];
        var unlinked = DistributionNumber.TryGetCve(name, out var cve) && !names.Contains(cve, StringComparer.OrdinalIgnoreCase) ? cve : null;
        if (unlinked != null)
        {
            names.Add(unlinked);
        }

        var (isExploited, likelihood) = ReadThreat(node);
        return new Vulnerability
        {
            Id = Vulnerability.ChooseId(names),
            Name = name,
            Names = names,
            UnlinkedCve = unlinked,
            Source = DependencyTrackClient.GetText(node, "source") ?? throw CreateException(),
            Title = DependencyTrackClient.GetText(node, "title"),
            Description = DependencyTrackClient.GetText(node, "description"),
            Severity = DependencyTrackClient.GetText(node, "severity"),
            Score = GetNumber(node, "cvssV4Score") ?? GetNumber(node, "cvssV3BaseScore") ?? GetNumber(node, "cvssV2BaseScore"),
            IsExploited = isExploited,
            Likelihood = likelihood,
        };
    }

    // Null for the violation of any other policy
    private static UncheckedComponent? ParseViolation(JsonNode node)
    {
        var policy = DependencyTrackClient.GetText(node["policyCondition"]?["policy"], "name");
        var hasNoPublicSource = policy?.StartsWith(NoPublicSourcePolicy, StringComparison.OrdinalIgnoreCase) == true;
        if ((!hasNoPublicSource && (policy?.StartsWith(NotCheckedPolicy, StringComparison.OrdinalIgnoreCase) != true)) || (node["component"] == null))
        {
            return null;
        }

        var component = ComponentName.Parse(node["component"]);
        return new UncheckedComponent(GetId(DependencyTrackClient.GetText(node["project"], "uuid")), component, IsIdentified(component, node["component"]), hasNoPublicSource);
    }

    public static bool IsIdentified(ComponentName component, JsonNode? node) => (component.Purl != null) || !string.IsNullOrEmpty(DependencyTrackClient.GetText(node, "cpe"));

    /// <summary>Whether attackers use a vulnerability, and how likely that is. Its record has the same fields as a finding.</summary>
    public static (bool? IsExploited, double? Likelihood) ReadThreat(JsonNode vulnerability) =>
        ((vulnerability["isKev"] as JsonValue)?.TryGetValue<bool>(out var isExploited) == true ? isExploited : null, GetNumber(vulnerability, "epssScore"));

    private static double? GetNumber(JsonNode node, string name) => (node[name] as JsonValue)?.TryGetValue<double>(out var number) == true ? number : null;

    private static Guid GetId(string? text) => Guid.TryParse(text, out var id) ? id : throw CreateException();

    private static HubException CreateException() => new("A vulnerability has not the expected content. Is this Dependency-Track 5?");
}
