using System.CommandLine;
using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Settings;

internal static class ConfigureCommand
{
    public const int Done = 0;
    public const int Failed = 1;

    public static Command Create()
    {
        var settings = new Option<FileInfo>("--settings")
        {
            Description = "The JSON file with the settings, such as config/dependency-track.json",
            Required = true,
        };
        var hub = DependencyTrackConnection.CreateOption();
        var dryRun = new Option<bool>("--dry-run")
        {
            Description = "Shows what would change, and changes nothing",
        };

        var command = new Command("configure", "Brings the settings of Dependency-Track in line with a file") { settings, hub, dryRun };
        command.SetAction((result, cancellationToken) => RunAsync(result.GetRequiredValue(settings), result.GetRequiredValue(hub), result.GetValue(dryRun), cancellationToken));
        return command;
    }

    private static async Task<int> RunAsync(FileInfo settings, string address, bool dryRun, CancellationToken cancellationToken)
    {
        try
        {
            using var connection = DependencyTrackConnection.Open(address);
            return await RunAsync(new HubConfigurator(connection.Client), settings, dryRun, Console.Out, Console.Error, cancellationToken).ConfigureAwait(false);
        }
        catch (HubException ex)
        {
            Console.Error.WriteLine($"Nothing was changed. {ex.Message}");
            return Failed;
        }
    }

    public static async Task<int> RunAsync(HubConfigurator configurator, FileInfo settings, bool dryRun, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configurator);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        IReadOnlyList<HubChange> changes;
        try
        {
            var wanted = HubSettings.Read(await File.ReadAllBytesAsync(settings.FullName, cancellationToken).ConfigureAwait(false));
            changes = await configurator.PlanAsync(wanted, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is CollectionException or HubException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"Nothing was changed. {ex.Message}");
            return Failed;
        }

        var changed = 0;
        foreach (var change in dryRun ? [] : changes)
        {
            try
            {
                await change.ApplyAsync(cancellationToken).ConfigureAwait(false);
                changed++;
                output.WriteLine(change.Description);
            }
            catch (HubException ex)
            {
                error.WriteLine($"Not changed: {change.Description}. {ex.Message}");

                // One registry that the hub refuses to change must not leave the others on
                if (!ex.ConcernsOneProject)
                {
                    error.WriteLine($"Stopped after {changed} of {changes.Count} changes. It is safe to run it again.");
                    return Failed;
                }
            }
        }

        if (dryRun)
        {
            foreach (var change in changes)
            {
                output.WriteLine(change.Description);
            }
        }
        else if (changed < changes.Count)
        {
            error.WriteLine($"{changed} of {changes.Count} changes were made. Dependency-Track refused the others, so correct them there and run it again.");
            return Failed;
        }

        output.WriteLine(changes.Count == 0 ? "Dependency-Track already has these settings" : dryRun ? $"{changes.Count} settings would change" : $"{changed} settings changed");
        return Done;
    }
}
