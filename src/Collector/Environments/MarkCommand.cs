using System.CommandLine;
using System.Globalization;
using System.Net;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Environments;

internal static class MarkCommand
{
    public const int Done = 0;
    public const int Failed = 1;

    /// <summary>Everything possible was done, but what is in use is not fully known.</summary>
    public const int DoneWithProblems = 2;

    public static Command Create()
    {
        var environments = new Option<DirectoryInfo>("--environments")
        {
            Description = "The folder with one SBOM for each environment and cluster",
            Required = true,
        };
        var hub = VardhallConnection.CreateOption("Marking builds in use");
        var remove = new Option<string[]>("--remove")
        {
            Description = "An environment that does not exist any more. Can be repeated",
            DefaultValueFactory = _ => [],
        };
        var maximumAge = new Option<int>("--max-age-days")
        {
            Description = "How old a file may be before it is not trusted",
            DefaultValueFactory = _ => 2,
        };
        maximumAge.Validators.Add(result =>
        {
            // Reading the value would throw when it is not a number
            if ((result.Tokens.Count == 1) && (!int.TryParse(result.Tokens[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var days) || (days is < 1 or > MarkRequest.MaximumDays)))
            {
                result.AddError($"--max-age-days has to be from 1 to {MarkRequest.MaximumDays}.");
            }
        });
        var deactivateApplications = new Option<bool>("--deactivate-applications")
        {
            Description = "Also makes unused applications and bundles inactive. Only when no application is installed outside of a known container",
        };
        var dryRun = new Option<bool>("--dry-run")
        {
            Description = "Shows what would change, and changes nothing",
        };

        var command = new Command("mark", "Marks in the hub which containers and applications are in use, and where") { environments, hub, remove, maximumAge, deactivateApplications, dryRun };
        command.SetAction((result, cancellationToken) => RunAsync(
            result.GetRequiredValue(environments),
            result.GetRequiredValue(hub),
            result.GetRequiredValue(remove),
            result.GetRequiredValue(maximumAge),
            result.GetValue(deactivateApplications),
            result.GetValue(dryRun),
            cancellationToken));
        return command;
    }

    private static async Task<int> RunAsync(DirectoryInfo folder, string hub, IReadOnlyList<string> removed, int maximumAgeDays, bool deactivateApplications, bool dryRun, CancellationToken cancellationToken)
    {
        try
        {
            using var connection = VardhallConnection.Open(hub);
            return await RunAsync(connection.Client, folder, removed, maximumAgeDays, deactivateApplications, dryRun, Console.Out, Console.Error, cancellationToken).ConfigureAwait(false);
        }
        catch (HubException ex)
        {
            Console.Error.WriteLine($"Nothing was changed. {ex.Message}");
            return Failed;
        }
    }

    public static async Task<int> RunAsync(VardhallClient hub, DirectoryInfo folder, IReadOnlyList<string> removed, int maximumAgeDays, bool deactivateApplications, bool dryRun, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        MarkRequest request;
        try
        {
            // One bad file stops the run before the hub is used
            request = new MarkRequest { Environments = EnvironmentSbomReader.ReadFolder(folder), Removed = removed, MaximumAgeDays = maximumAgeDays, DeactivateApplications = deactivateApplications, IsDryRun = dryRun };
        }
        catch (Exception ex) when (ex is CollectionException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"Nothing was changed. {ex.Message}");
            return Failed;
        }

        MarkResult result;
        try
        {
            result = await hub.MarkAsync(request, cancellationToken).ConfigureAwait(false);
        }
        // The hub says 503 with a reason, and before it changes something. A proxy says it too, and then nobody knows how far the hub came
        catch (HubException ex) when (!dryRun && ((ex.StatusCode is null or >= HttpStatusCode.InternalServerError) && !((ex.StatusCode == HttpStatusCode.ServiceUnavailable) && (ex.Reason.Length > 0))))
        {
            error.WriteLine($"{ex.Message} Some builds may have been changed. It is safe to run it again.");
            return Failed;
        }
        catch (HubException ex)
        {
            error.WriteLine($"Nothing was changed. {ex.Message}");
            return Failed;
        }

        return Write(request, result, output, error);
    }

    private static int Write(MarkRequest request, MarkResult result, TextWriter output, TextWriter error)
    {
        foreach (var change in result.Changes)
        {
            output.WriteLine(Describe(change));
        }

        foreach (var failure in result.Failures)
        {
            error.WriteLine(failure);
        }

        foreach (var container in result.Unknown)
        {
            output.WriteLine($"Not checked, no SBOM in the hub: {container}");
        }

        foreach (var unknown in result.UnknownApplications)
        {
            output.WriteLine($"Not checked, no SBOM in the hub: {unknown.Application}, in {unknown.Container}");
        }

        foreach (var container in result.Unlinked)
        {
            output.WriteLine($"Nothing says which applications {container} ships");
        }

        foreach (var build in result.Empty)
        {
            output.WriteLine($"No SBOM was ever imported for {build}. Upload it again, or delete the entry");
        }

        // Without the option nothing was asked of the applications, so there is nothing to attend to
        var isHeldBack = request.DeactivateApplications && (result.Unlinked.Count + result.Empty.Count > 0);
        if (isHeldBack)
        {
            error.WriteLine("Attention: no application and no bundle became inactive, because the applications in use are not fully known.");
        }

        foreach (var name in result.AlreadyRemoved)
        {
            output.WriteLine($"Nothing to remove, the hub does not know the environment {name}");
        }

        foreach (var problem in result.Problems)
        {
            error.WriteLine($"Attention: {problem}");
        }

        if (result.Problems.Count > 0)
        {
            error.WriteLine("Attention: no build became inactive, because what is in use is not fully known.");
        }

        output.WriteLine($"{request.Environments.Count} files, {(request.IsDryRun ? $"{result.Planned} builds would change" : $"{result.Changes.Count} of {result.Planned} builds changed")}, {result.Unknown.Count} containers and {result.UnknownApplications.Select(x => x.Application).Distinct().Count()} applications not checked");

        return result.Failures.Count > 0 ? Failed : (result.Problems.Count > 0) || isHeldBack ? DoneWithProblems : Done;
    }

    private static string Describe(MarkedBuild change)
    {
        var usage = change.Environments.Count == 0 ? "not in use" : string.Join(", ", change.Environments.Select(x => UsagePlanner.TagPrefix + x));
        return $"{change.Build}: {(change.IsActive ? "active" : "inactive")}, {usage}";
    }
}
