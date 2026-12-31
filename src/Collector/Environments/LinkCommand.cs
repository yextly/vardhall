using System.CommandLine;
using System.Net;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Environments;

/// <summary>"vardhall link" and "vardhall unlink". Each call is about one environment, cluster or VM, and says nothing about the others.</summary>
internal static class LinkCommand
{
    public const int Done = 0;
    public const int Failed = 1;

    /// <summary>It was done, but a person should look at something.</summary>
    public const int DoneWithProblems = 2;

    private const string PlaceDescription = "The environment, cluster or VM, such as environments/contoso/test, clusters/cluster-1 or vms/web-01";

    public static Command Create()
    {
        var place = new Argument<string>("place") { Description = PlaceDescription };
        var paths = new Argument<string[]>("path")
        {
            Description = "What runs there, such as bundles/contoso-suite/7.1. For an environment also its cluster and its VMs, and for a cluster its nodes. Can be repeated",
            Arity = ArgumentArity.ZeroOrMore,
        };
        var from = new Option<FileInfo>("--from")
        {
            Description = "The environment SBOM with all the containers there, instead of the paths",
        };
        var days = CreateDaysOption();
        var hub = CreateHubOption();
        var dryRun = CreateDryRunOption();

        var command = new Command("link", "Says what runs in an environment, in a cluster or on a VM") { place, paths, from, days, hub, dryRun };
        command.SetAction((result, cancellationToken) => RunAsync(
            result.GetRequiredValue(hub),
            client => RunAsync(client, result.GetRequiredValue(place), result.GetValue(paths) ?? [], result.GetValue(from), result.GetValue(days), result.GetValue(dryRun), Console.Out, Console.Error, cancellationToken)));
        return command;
    }

    public static Command CreateUnlink()
    {
        var place = new Argument<string>("place") { Description = PlaceDescription };
        var paths = new Argument<string[]>("path")
        {
            Description = "What does not run there any more, such as containers/registry.example.com/web/shop/1.4.0. Can be repeated",
            Arity = ArgumentArity.OneOrMore,
        };
        var hub = CreateHubOption();
        var dryRun = CreateDryRunOption();

        var command = new Command("unlink", "Says that something does not run in an environment, in a cluster or on a VM any more") { place, paths, hub, dryRun };
        command.SetAction((result, cancellationToken) => RunAsync(
            result.GetRequiredValue(hub),
            client => RunUnlinkAsync(client, result.GetRequiredValue(place), result.GetValue(paths) ?? [], result.GetValue(dryRun), Console.Out, Console.Error, cancellationToken)));
        return command;
    }

    /// <param name="hub">Where it is saved.</param>
    /// <param name="place">The path of the environment, cluster or VM.</param>
    /// <param name="paths">What runs there.</param>
    /// <param name="file">Null when the paths say it.</param>
    /// <param name="days">For how long it counts. Null for the time that the instance has chosen.</param>
    /// <param name="dryRun">Whether to change nothing.</param>
    /// <param name="output">For what was done.</param>
    /// <param name="error">For what a person should look at.</param>
    /// <param name="cancellationToken">Stops it.</param>
    public static async Task<int> RunAsync(VardhallClient hub, string place, IReadOnlyList<string> paths, FileInfo? file, int? days, bool dryRun, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(error);

        EnvironmentSbom? list = null;
        try
        {
            if (file != null)
            {
                list = EnvironmentSbomReader.Read(await File.ReadAllBytesAsync(file.FullName, cancellationToken).ConfigureAwait(false));
            }
        }
        catch (Exception ex) when (ex is CollectionException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"Nothing was changed. {ex.Message}");
            return Failed;
        }

        return await SendAsync(hub, new LinkRequest { Place = place, Paths = paths, File = list, Days = days, IsDryRun = dryRun }, isLinking: true, output, error, cancellationToken).ConfigureAwait(false);
    }

    public static Task<int> RunUnlinkAsync(VardhallClient hub, string place, IReadOnlyList<string> paths, bool dryRun, TextWriter output, TextWriter error, CancellationToken cancellationToken) =>
        SendAsync(hub, new LinkRequest { Place = place, Paths = paths, IsDryRun = dryRun }, isLinking: false, output, error, cancellationToken);

    internal static Option<int?> CreateDaysOption() => new("--days") { Description = $"For how many days it counts, 1 to {RenewRequest.MaximumDays}. Without it, the limit of the instance decides. It never becomes shorter" };

    private static Option<string> CreateHubOption() => VardhallConnection.CreateOption("Reporting what runs");

    internal static Option<bool> CreateDryRunOption() => new("--dry-run") { Description = "Shows what would change, and changes nothing" };

    internal static async Task<int> RunAsync(string address, Func<VardhallClient, Task<int>> run)
    {
        try
        {
            using var connection = VardhallConnection.Open(address);
            return await run(connection.Client).ConfigureAwait(false);
        }
        catch (HubException ex)
        {
            Console.Error.WriteLine($"Nothing was changed. {ex.Message}");
            return Failed;
        }
    }

    private static async Task<int> SendAsync(VardhallClient hub, LinkRequest request, bool isLinking, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        ItemPath place;
        LinkResult result;
        try
        {
            // One wrong path stops it before the hub is used
            (place, _) = request.Read();
            result = await hub.LinkAsync(request, isLinking, cancellationToken).ConfigureAwait(false);
        }
        catch (HubException ex) when (!request.IsDryRun && CanBeSaved(ex))
        {
            error.WriteLine($"{ex.Message} It may have been saved. It is safe to run it again.");
            return Failed;
        }
        catch (Exception ex) when (ex is CollectionException or HubException)
        {
            error.WriteLine($"Nothing was changed. {ex.Message}");
            return Failed;
        }

        return Write(place, result, request.IsDryRun, output, error);
    }

    // The hub says 503 with a reason, and before it changes something. A proxy says it too, and then nobody knows how far the hub came
    internal static bool CanBeSaved(HubException exception) =>
        (exception.StatusCode is null or >= HttpStatusCode.InternalServerError) && !((exception.StatusCode == HttpStatusCode.ServiceUnavailable) && (exception.Reason.Length > 0));

    private static int Write(ItemPath place, LinkResult result, bool isDryRun, TextWriter output, TextWriter error)
    {
        foreach (var path in result.Added)
        {
            output.WriteLine($"New: {path}");
        }

        foreach (var path in result.Back)
        {
            output.WriteLine($"Not retired any more: {path}");
        }

        foreach (var path in result.Removed)
        {
            output.WriteLine($"Not there any more: {path}");
        }

        foreach (var path in result.NotLinked)
        {
            output.WriteLine($"Nothing to take away, it was not linked: {path}");
        }

        foreach (var item in result.Renamed)
        {
            output.WriteLine($"Counts as the VM {item.To}: {item.From}");
        }

        foreach (var path in result.NotChecked)
        {
            output.WriteLine($"Not checked, no SBOM in the hub: {path}");
        }

        foreach (var path in result.ApplicationsNotKnown)
        {
            output.WriteLine($"Nothing says which applications are inside: {path}");
        }

        foreach (var problem in result.Problems)
        {
            error.WriteLine($"Attention: {problem}");
        }

        output.WriteLine($"{place}: {result.Added.Count} new, {result.Removed.Count} not there any more, {result.Kept.Count} as before{(isDryRun ? ". Nothing was changed, because this is a dry run" : "")}");
        return result.Problems.Count > 0 ? DoneWithProblems : Done;
    }
}
