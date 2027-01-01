using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Vulnerabilities;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.DependencyTrackPlugin;

/// <summary>Offers what Dependency-Track found, and what it did not check.</summary>
internal sealed class CveFindingsService(DependencyTrackClient client, IHub hub, PreviewReader previews, CveReader cves, SourceLoads loads, PluginList plugins, ILogger<CveFindingsService> logger) : CveFindings.CveFindingsBase
{
    public override async Task GetFindings(FindingsRequest request, IServerStreamWriter<FindingsPart> responseStream, ServerCallContext context)
    {
        plugins.Require(request.PluginId, PluginKind.CveFindings);

        var projects = await ReadAsync("VIEW_PORTFOLIO", () => hub.GetProjectsAsync(context.CancellationToken)).ConfigureAwait(false);
        // Before the findings: when the list is loaded in between, their "no" is still the one without it
        var isListLoaded = await ExploitedList.IsLoadedAsync(client, logger, context.CancellationToken).ConfigureAwait(false);
        var findings = await ReadAsync("VIEW_VULNERABILITY", () => FindingReader.ReadFindingsAsync(client, context.CancellationToken)).ConfigureAwait(false);
        var knowsExploited = isListLoaded == true;
        var (facts, knowsAll) = await cves.ReadAsync(findings, isListLoaded, context.CancellationToken).ConfigureAwait(false);
        var (uncheckedComponents, problem, failure) = await TryReadUncheckedAsync(context.CancellationToken).ConfigureAwait(false);

        var failedLoads = await loads.ReadFailedAsync(context.CancellationToken).ConfigureAwait(false);

        Task WriteAsync(FindingsPart part) => responseStream.WriteAsync(part, context.CancellationToken);

        // A build uploaded after the list of builds was read. It would otherwise disappear without a word
        var known = projects.Select(x => x.Uuid).ToHashSet();
        var added = findings.Select(x => x.Project).Where(x => !known.Contains(x)).Distinct().Count();

        // Many problems pass by themselves
        await WriteAsync(new FindingsPart { Validity = PluginWebHost.CreateValidity((problem == null) && (added == 0) && knowsAll ? PluginWebHost.Validity : TimeSpan.Zero) }).ConfigureAwait(false);
        if (problem != null)
        {
            await WriteAsync(new FindingsPart { Problem = problem }).ConfigureAwait(false);
        }

        if (!knowsAll)
        {
            await WriteAsync(new FindingsPart { Problem = "Whether attackers use some vulnerabilities, or how likely that is, is not known now, because Dependency-Track did not answer." }).ConfigureAwait(false);
        }

        if (failure != null)
        {
            await WriteAsync(new FindingsPart { Failure = failure }).ConfigureAwait(false);
        }

        // Not as a problem too: that is for something that passes soon, and the pages count as incomplete until then
        foreach (var load in failedLoads)
        {
            await WriteAsync(new FindingsPart { Failure = load }).ConfigureAwait(false);
        }

        foreach (var project in projects)
        {
            await WriteAsync(new FindingsPart { Build = CreateResult(project, uncheckedComponents != null) }).ConfigureAwait(false);
        }

        if (added > 0)
        {
            await WriteAsync(new FindingsPart { Problem = $"The vulnerabilities of {added} new {(added == 1 ? "build" : "builds")} are missing here until the next reading, because the list of builds was read before." }).ConfigureAwait(false);
        }

        var onlyPreviews = await previews.ReadAsync(findings, context.CancellationToken).ConfigureAwait(false);
        var sent = new HashSet<string>(StringComparer.Ordinal);
        foreach (var finding in findings.Where(x => known.Contains(x.Project)))
        {
            var id = $"{finding.Vulnerability.Source}/{finding.Vulnerability.Name}";
            if (sent.Add(id))
            {
                await WriteAsync(new FindingsPart { Vulnerability = Create(id, finding.Vulnerability, AddFacts(finding.Vulnerability, facts), knowsExploited) }).ConfigureAwait(false);
            }

            await WriteAsync(new FindingsPart { Finding = Create(id, finding, onlyPreviews) }).ConfigureAwait(false);
        }

        foreach (var component in uncheckedComponents?.Where(x => known.Contains(x.Project)) ?? [])
        {
            await WriteAsync(new FindingsPart
            {
                Unchecked = new Plugins.V1.UncheckedComponent { BuildId = component.Project.ToString(), Component = InventoryService.Create(component.Component), IsIdentified = component.IsIdentified, HasNoPublicSource = component.HasNoPublicSource },
            }).ConfigureAwait(false);
        }
    }

    public override async Task<Plugins.V1.AffectedBuilds> FindVulnerability(VulnerabilityRequest request, ServerCallContext context)
    {
        plugins.Require(request.PluginId, PluginKind.CveFindings);
        PluginList.RequireArgument(request.Number.Length > 0, "The number of the vulnerability is missing.");

        var (names, builds) = await ReadAsync("VIEW_PORTFOLIO", () => new VulnerabilitySearch(client).FindIdsAsync(request.Number, context.CancellationToken)).ConfigureAwait(false);
        return new Plugins.V1.AffectedBuilds
        {
            IsKnown = names.Count > 0,
            Numbers = { names },
            BuildIds = { builds.Select(x => x.ToString()) },
        };
    }

    private static async Task<T> ReadAsync<T>(string permission, Func<Task<T>> read)
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (HubException ex)
        {
            throw PluginWebHost.Explain(ex, ex.Describe(permission));
        }
    }

    // The findings are still true without this, so it is no reason to answer with nothing
    private async Task<(IReadOnlyList<Collector.DependencyTrack.UncheckedComponent>? Components, string? Problem, SourceFailure? Failure)> TryReadUncheckedAsync(CancellationToken cancellationToken)
    {
        try
        {
            return (await FindingReader.ReadUncheckedAsync(client, cancellationToken).ConfigureAwait(false), null, null);
        }
        catch (HubException ex)
        {
            Log.PartlyRead(logger, DependencyTrackConnection.Redact(ex.Message));
            return (null, $"Which components could not be checked is not known. {ex.Describe("VIEW_POLICY_VIOLATION")}", PluginWebHost.CreateFailure(ex));
        }
    }

    private static BuildResult CreateResult(HubProject project, bool knowsUnchecked)
    {
        var reason = project.IsBundle ? "A bundle only lists other builds. Those are checked."
            : project.LastImport == null ? "It has no SBOM."
            : !project.IsActive ? "It is obsolete, so it is not checked any more."
            : !project.IsAnalyzed ? "Its last SBOM was not checked yet."
            : null;

        return new BuildResult
        {
            BuildId = project.Uuid.ToString(),
            Outcome = reason == null ? Outcome.Checked : Outcome.NotChecked,
            Reason = reason ?? "",
            KnowsUnchecked = knowsUnchecked,
        };
    }

    private static Plugins.V1.Finding Create(string id, Collector.DependencyTrack.Finding finding, IReadOnlyDictionary<(string Vulnerability, string Cpe), bool> onlyPreviews)
    {
        var result = new Plugins.V1.Finding
        {
            BuildId = finding.Project.ToString(),
            VulnerabilityId = id,
            Component = InventoryService.Create(finding.Component),
            FoundBy = finding.Analyzer ?? "",
            FoundAt = finding.FoundAt?.ToTimestamp(),
        };
        if (finding.SourcePackage is { } source)
        {
            result.SourcePackage = new Plugins.V1.SourcePackage { Release = source.Release, Name = source.Name, Version = source.Version };
        }

        if (PreviewReader.IsCandidate(finding) && onlyPreviews.TryGetValue((finding.Vulnerability.Name, finding.Cpe!), out var hasOnlyPreviews))
        {
            result.HasOnlyPreviews = hasOnlyPreviews;
        }

        return result;
    }

    // What Dependency-Track says for the number of a distribution is not about its CVE number
    private static CveFacts AddFacts(Collector.DependencyTrack.Vulnerability vulnerability, IReadOnlyDictionary<string, CveFacts> facts)
    {
        if (vulnerability.UnlinkedCve is not { } cve)
        {
            return new CveFacts(vulnerability.IsExploited, vulnerability.Likelihood);
        }

        var known = facts.GetValueOrDefault(cve);
        return new CveFacts(vulnerability.IsExploited == true ? true : known.IsExploited, known.Likelihood);
    }

    private static Plugins.V1.Vulnerability Create(string id, Collector.DependencyTrack.Vulnerability vulnerability, CveFacts facts, bool knowsExploited)
    {
        var result = new Plugins.V1.Vulnerability
        {
            Id = id,
            Number = vulnerability.Name,
            Numbers = { vulnerability.Names },
            Source = vulnerability.Source,
            Title = vulnerability.Title ?? "",
            Description = vulnerability.Description ?? "",
            Severity = vulnerability.Severity?.ToUpperInvariant() switch
            {
                "CRITICAL" => Severity.Critical,
                "HIGH" => Severity.High,
                "MEDIUM" => Severity.Medium,
                "LOW" => Severity.Low,
                "INFO" => Severity.Info,
                _ => Severity.Unspecified,
            },
        };
        if (vulnerability.Score is { } score)
        {
            result.Score = score;
        }

        // Without the list, a "no" says nothing
        if ((facts.IsExploited is { } isExploited) && (isExploited || knowsExploited))
        {
            result.IsExploited = isExploited;
        }

        if (facts.Likelihood is { } likelihood)
        {
            result.Likelihood = likelihood;
        }

        return result;
    }
}
