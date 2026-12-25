using System.CommandLine;
using System.Globalization;
using Yextly.Vardhall.Collector.Hub;

namespace Yextly.Vardhall.Collector.Environments;

internal static class MarkCommand
{
    public const string KeyVariable = "VARDHALL_HUB_KEY";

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
        var hub = new Option<string>("--hub")
        {
            Description = $"The address of Dependency-Track. Its API key comes from the environment variable {KeyVariable}",
            Required = true,
        };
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
            if ((result.Tokens.Count == 1) && (!int.TryParse(result.Tokens[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var days) || (days is < 1 or > 365)))
            {
                result.AddError("--max-age-days has to be from 1 to 365.");
            }
        });
        var dryRun = new Option<bool>("--dry-run")
        {
            Description = "Shows what would change, and changes nothing",
        };

        var command = new Command("mark", "Marks in the hub which container builds are in use, and where") { environments, hub, remove, maximumAge, dryRun };
        command.SetAction((result, cancellationToken) => RunAsync(
            result.GetRequiredValue(environments),
            result.GetRequiredValue(hub),
            result.GetRequiredValue(remove),
            TimeSpan.FromDays(result.GetRequiredValue(maximumAge)),
            result.GetValue(dryRun),
            cancellationToken));
        return command;
    }

    private static async Task<int> RunAsync(DirectoryInfo folder, string hub, IReadOnlyList<string> removed, TimeSpan maximumAge, bool dryRun, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(hub, UriKind.Absolute, out var address) || (address.Scheme is not ("https" or "http")))
        {
            Console.Error.WriteLine("Nothing was changed. The address of the hub has to start with https:// or http://.");
            return Failed;
        }

        // A key read from a file often ends with a new line
        var key = Environment.GetEnvironmentVariable(KeyVariable)?.Trim();
        if (string.IsNullOrEmpty(key) || !key.All(x => x is > ' ' and <= '~'))
        {
            Console.Error.WriteLine($"Nothing was changed. The environment variable {KeyVariable} has no valid API key.");
            return Failed;
        }

        // A redirect could send the key to another server
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler);
        return await RunAsync(new DependencyTrackHub(client, address, key), folder, removed, DateTimeOffset.UtcNow, maximumAge, dryRun, Console.Out, Console.Error, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<int> RunAsync(IHub hub, DirectoryInfo folder, IReadOnlyList<string> removed, DateTimeOffset now, TimeSpan maximumAge, bool dryRun, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        UsagePlan plan;
        int files;
        try
        {
            // The files come first, so a bad one stops the run before the hub is used
            var environments = EnvironmentSbomReader.ReadFolder(folder);
            var projects = await hub.GetProjectsAsync(cancellationToken).ConfigureAwait(false);
            plan = UsagePlanner.Create(projects, environments, removed, now, maximumAge);
            files = environments.Count;
        }
        catch (Exception ex) when (ex is CollectionException or HubException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"Nothing was changed. {ex.Message}");
            return Failed;
        }

        var (changed, isComplete) = dryRun ? (0, true) : await ApplyAsync(hub, plan.Changes, output, error, cancellationToken).ConfigureAwait(false);
        if (dryRun)
        {
            foreach (var change in plan.Changes)
            {
                output.WriteLine(Describe(change));
            }
        }

        foreach (var container in plan.Unknown)
        {
            output.WriteLine($"Not checked, no SBOM in the hub: {container}");
        }

        foreach (var name in plan.AlreadyRemoved)
        {
            output.WriteLine($"Nothing to remove, the hub does not know the environment {name}");
        }

        foreach (var problem in plan.Problems)
        {
            error.WriteLine($"Attention: {problem}");
        }

        if (plan.Problems.Count > 0)
        {
            error.WriteLine("Attention: no build became inactive, because what is in use is not fully known.");
        }

        output.WriteLine($"{files} files, {(dryRun ? $"{plan.Changes.Count} builds would change" : $"{changed} of {plan.Changes.Count} builds changed")}, {plan.Unknown.Count} containers not checked");

        return !isComplete ? Failed : plan.Problems.Count > 0 ? DoneWithProblems : Done;
    }

    private static async Task<(int Changed, bool IsComplete)> ApplyAsync(IHub hub, IReadOnlyList<ProjectChange> changes, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var changed = 0;
        var isComplete = true;
        var isUsageApplied = true;

        foreach (var change in changes)
        {
            if (!change.IsActive && !isUsageApplied)
            {
                error.WriteLine("Stopped before making builds inactive, because a build in use could not be changed.");
                break;
            }

            try
            {
                await hub.UpdateAsync(change.Project.Uuid, change.Tags, UsagePlanner.IsEnvironmentTag, change.IsActive, cancellationToken).ConfigureAwait(false);
                changed++;
                output.WriteLine(Describe(change));
            }
            catch (HubException ex)
            {
                isComplete = false;
                isUsageApplied &= !change.IsActive;
                error.WriteLine($"{change.Project}: {ex.Message}");

                if (!ex.ConcernsOneProject)
                {
                    error.WriteLine("Stopped. This last build may have been changed. It is safe to run it again.");
                    break;
                }
            }
        }

        return (changed, isComplete);
    }

    private static string Describe(ProjectChange change)
    {
        var usage = change.Tags.Count == 0 ? "not in use" : string.Join(", ", change.Tags.Order(StringComparer.Ordinal));
        return $"{change.Project}: {(change.IsActive ? "active" : "inactive")}, {usage}";
    }
}
