using System.CommandLine;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Environments;

internal static class ListCommand
{
    public const int Done = 0;
    public const int Failed = 1;

    public static Command Create()
    {
        var path = new Argument<string>("path")
        {
            Description = "What to show, such as environments/contoso/test or bundles/contoso-suite/7.1. With a / at the end, everything that starts with it",
        };
        var hub = VardhallConnection.CreateOption("Reading");
        var holders = new Option<bool>("--holders")
        {
            Description = "Shows what leads to it, instead of what is inside",
        };

        var command = new Command("ls", "Shows what an environment, a cluster, a VM, a bundle or a container has inside") { path, hub, holders };
        command.SetAction((result, cancellationToken) => RunAsync(result.GetRequiredValue(path), result.GetRequiredValue(hub), result.GetValue(holders), cancellationToken));
        return command;
    }

    private static async Task<int> RunAsync(string path, string address, bool holders, CancellationToken cancellationToken)
    {
        try
        {
            using var connection = VardhallConnection.Open(address);
            return await RunAsync(connection.Client, path, holders, Console.Out, Console.Error, cancellationToken).ConfigureAwait(false);
        }
        catch (HubException ex)
        {
            Console.Error.WriteLine($"Nothing was read. {ex.Message}");
            return Failed;
        }
    }

    public static async Task<int> RunAsync(VardhallClient hub, string path, bool holders, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        ItemPath item;
        ItemList result;
        try
        {
            item = ItemPath.Parse(path);
            result = await hub.ListAsync(item, holders, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is CollectionException or HubException)
        {
            error.WriteLine($"Nothing is shown. {ex.Message}");
            return Failed;
        }

        foreach (var entry in result.Items)
        {
            Write(entry, 0, output);
        }

        foreach (var problem in result.Problems)
        {
            error.WriteLine($"Attention: {problem}");
        }

        if (holders && result.Items.All(x => x.Items.Count == 0))
        {
            output.WriteLine(item.Kind == ItemKind.Application
                ? "Nothing in the hub leads to it. An application can also run outside of the containers that the hub knows."
                : "Nothing in the hub leads to it.");
        }

        return Done;
    }

    private static void Write(ItemEntry entry, int depth, TextWriter output)
    {
        output.WriteLine($"{new string(' ', depth * 2)}{entry.Path}{Describe(entry)}");
        foreach (var item in entry.Items)
        {
            Write(item, depth + 1, output);
        }
    }

    private static string Describe(ItemEntry entry)
    {
        List<string> notes = [.. entry.Notes.Select(Describe)];
        if (entry.Time is { } time)
        {
            notes.Add(time.Until is not { } until ? "stays" : time.IsOver ? $"over since {RenewCommand.FormatDay(until)}" : $"until {RenewCommand.FormatDay(until)}");
            if (time.RenewedAt is { } renewed)
            {
                notes.Add($"renewed {RenewCommand.FormatDay(renewed)} by {time.RenewedBy}");
            }
        }

        return notes.Count == 0 ? "" : $"  ({string.Join(", ", notes)})";
    }

    private static string Describe(ItemNote note) => note switch
    {
        ItemNote.NoSbom => "no SBOM",
        ItemNote.Inactive => "inactive",
        ItemNote.Retired => "retired",
        ItemNote.ApplicationsNotKnown => "applications not known",
        _ => "no version",
    };
}
