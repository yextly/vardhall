using System.CommandLine;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Environments;

/// <summary>"vardhall retire". It ends builds, environments, clusters and VMs at once.</summary>
internal static class RetireCommand
{
    public static Command Create()
    {
        var paths = new Argument<string[]>("path")
        {
            Description = "What to retire, such as bundles/contoso-suite/7.1 or environments/contoso/test. With a / at the end, everything that starts with it. Can be repeated",
            Arity = ArgumentArity.OneOrMore,
        };
        var line = new Option<string?>("--line") { Description = "Only the builds of this version line, such as 26.2. The path has to be a folder, such as bundles/contoso-suite/" };
        var recursive = new Option<bool>("--recursive") { Description = "Retire everything in a folder. Without it, the command only shows what is in there" };
        var undo = new Option<bool>("--undo") { Description = "Take a retirement back. It works until Dependency-Track deletes the build" };
        var hub = VardhallConnection.CreateOption("Retiring what is obsolete");
        var dryRun = LinkCommand.CreateDryRunOption();

        var command = new Command("retire", "Ends builds, environments, clusters or VMs at once, when nothing holds them any more") { paths, line, recursive, undo, hub, dryRun };
        command.SetAction((result, cancellationToken) => LinkCommand.RunAsync(
            result.GetRequiredValue(hub),
            client => RunAsync(
                client,
                new RetireRequest { Paths = result.GetValue(paths) ?? [], Line = result.GetValue(line), IsRecursive = result.GetValue(recursive), IsUndo = result.GetValue(undo), IsDryRun = result.GetValue(dryRun) },
                Console.Out,
                Console.Error,
                cancellationToken)));
        return command;
    }

    public static async Task<int> RunAsync(VardhallClient hub, RetireRequest request, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        RetireResult result;
        try
        {
            // One wrong path stops it before the hub is used
            request.Read();
            result = await hub.RetireAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HubException ex) when (!request.IsDryRun && LinkCommand.CanBeSaved(ex))
        {
            error.WriteLine($"{ex.Message} It may have been saved. It is safe to run it again.");
            return LinkCommand.Failed;
        }
        catch (Exception ex) when (ex is CollectionException or HubException)
        {
            error.WriteLine($"Nothing was changed. {ex.Message}");
            return LinkCommand.Failed;
        }

        foreach (var path in result.Changed)
        {
            output.WriteLine($"{(request.IsUndo ? "Back" : "Retired")}: {path}");
        }

        foreach (var item in result.Skipped)
        {
            (item.NeedsAttention ? error : output).WriteLine($"{(item.NeedsAttention ? "Attention: " : "")}{item.Path}: {item.Reason}");
        }

        foreach (var problem in result.Problems)
        {
            error.WriteLine($"Attention: {problem}");
        }

        if (result.NeedsRecursive)
        {
            error.WriteLine("Nothing was changed, because a path is a folder. Add --recursive to do this with everything above.");
            return LinkCommand.Failed;
        }

        output.WriteLine($"{result.Changed.Count} {(request.IsUndo ? "back" : "retired")}, {result.Skipped.Count} not{(request.IsDryRun ? ". Nothing was changed, because this is a dry run" : "")}");
        return (result.Problems.Count > 0) || result.Skipped.Any(x => x.NeedsAttention) ? LinkCommand.DoneWithProblems : LinkCommand.Done;
    }
}
