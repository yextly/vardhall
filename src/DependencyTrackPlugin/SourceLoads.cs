using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Google.Protobuf.WellKnownTypes;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Uploads;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.DependencyTrackPlugin;

/// <summary>
/// The sources of vulnerabilities that Dependency-Track could not load the last time. It loads them once a day, and says nothing about a failure
/// together with its findings. A new one has nearly no vulnerabilities then.
/// </summary>
internal sealed class SourceLoads(DependencyTrackClient client, ILogger<SourceLoads> logger)
{
    private const string Sources = "/v2/extension-points/vuln-data-source/extensions";
    private const int LongestReason = 500;

    // Dependency-Track only knows the newest load, and deletes it after a day. Until one ends well, the data is still missing. When nobody
    // asks for a day after that, the failure stays until the next load
    private readonly ConcurrentDictionary<string, SourceFailure> _failed = new(StringComparer.Ordinal);

    /// <returns>Those that are known to have failed. Empty also when nobody can say it.</returns>
    public async Task<IReadOnlyList<SourceFailure>> ReadFailedAsync(CancellationToken cancellationToken)
    {
        try
        {
            var body = await ReadAsync(Sources, cancellationToken).ConfigureAwait(false);
            var names = (body?["items"] as JsonArray ?? []).OfType<JsonObject>().Select(x => DependencyTrackClient.GetText(x, "name")).OfType<string>();
            await Task.WhenAll(names.Select(x => TryUpdateAsync(x, cancellationToken))).ConfigureAwait(false);
        }
        catch (HubException ex)
        {
            // The findings are still true. A key from before this was asked does not have the permission, and that is no reason to warn on a page
            LogUnknown("its sources of vulnerabilities", ex);
        }

        return [.. _failed.Values.OrderBy(x => x.Source, StringComparer.Ordinal)];
    }

    // One that cannot be asked does not hide the others
    private async Task TryUpdateAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            await UpdateAsync(name, cancellationToken).ConfigureAwait(false);
        }
        catch (HubException ex)
        {
            LogUnknown(name, ex);
        }
    }

    private async Task UpdateAsync(string name, CancellationToken cancellationToken)
    {
        JsonObject? run = null;
        try
        {
            run = await ReadAsync($"/v2/vuln-data-sources/{Uri.EscapeDataString(name)}/mirror-runs/latest", cancellationToken).ConfigureAwait(false);
        }
        catch (HubException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            // It was never loaded, or more than a day ago
        }

        var status = run == null ? null : DependencyTrackClient.GetText(run, "status");
        if (status == "COMPLETED")
        {
            _failed.TryRemove(name, out _);
            return;
        }

        if ((status != "FAILED") && !_failed.ContainsKey(name))
        {
            return;
        }

        if (status == "FAILED")
        {
            _failed[name] = CreateFailure(name, run!);
        }

        // Somebody can have switched it off after it failed
        var settings = await ReadAsync($"{Sources}/{Uri.EscapeDataString(name)}/config", cancellationToken).ConfigureAwait(false);
        if (!JsonNode.DeepEquals(settings?["config"]?["enabled"], true))
        {
            _failed.TryRemove(name, out _);
        }
    }

    // It is also this when everything was loaded, and only the numbers that Dependency-Track counts after it failed. Its answer does not tell them apart
    private SourceFailure CreateFailure(string name, JsonObject run)
    {
        var reason = SbomUpload.Show(LogText.HidePasswords(DependencyTrackConnection.Redact(DependencyTrackClient.GetText(run, "failure_reason") ?? "It does not say why")));
        Log.PartlyRead(logger, $"It could not load {name}: {(reason.Length > LongestReason ? reason[..LongestReason] : reason)}");

        var failure = new SourceFailure { Source = name.ToUpperInvariant(), Kind = SourceFailureKind.NotLoaded };
        if ((run["completed_at"] as JsonValue)?.TryGetValue(out long time) == true)
        {
            failure.AttemptedAt = DateTimeOffset.FromUnixTimeMilliseconds(time).ToTimestamp();
        }

        return failure;
    }

    private async Task<JsonObject?> ReadAsync(string path, CancellationToken cancellationToken) =>
        (await client.SendAsync(HttpMethod.Get, path, null, cancellationToken).ConfigureAwait(false)).Body as JsonObject;

    private void LogUnknown(string what, HubException exception) =>
        Log.PartlyRead(logger, $"Whether it could load {what} is not known. {exception.Describe("SYSTEM_CONFIGURATION_READ")} {DependencyTrackConnection.Redact(exception.Message)}");
}
