using System.CommandLine;
using System.Globalization;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Environments;

/// <summary>"vardhall renew". It starts the time of builds, or of what runs in an environment, again.</summary>
internal static class RenewCommand
{
    public static Command Create()
    {
        var paths = new Argument<string[]>("path")
        {
            Description = "What to renew, such as bundles/contoso-suite/7.1 or environments/contoso/test. With a / at the end, everything that starts with it. Can be repeated",
            Arity = ArgumentArity.OneOrMore,
        };
        var days = LinkCommand.CreateDaysOption();
        var hub = VardhallConnection.CreateOption("Reporting what runs");
        var dryRun = LinkCommand.CreateDryRunOption();

        var command = new Command("renew", "Starts the time of builds, or of what runs in an environment, again") { paths, days, hub, dryRun };
        command.SetAction((result, cancellationToken) => LinkCommand.RunAsync(
            result.GetRequiredValue(hub),
            client => RunAsync(client, new RenewRequest { Paths = result.GetValue(paths) ?? [], Days = result.GetValue(days), IsDryRun = result.GetValue(dryRun) }, Console.Out, Console.Error, cancellationToken)));
        return command;
    }

    public static async Task<int> RunAsync(VardhallClient hub, RenewRequest request, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        RenewResult result;
        try
        {
            // One wrong path stops it before the hub is used
            request.Read();
            result = await hub.RenewAsync(request, cancellationToken).ConfigureAwait(false);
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

        foreach (var item in result.Renewed)
        {
            output.WriteLine($"Until {FormatDay(item.Until)}: {Describe(item.Path, item.Place)}{(item.Stays ? ". It stays longer, because something else keeps it" : "")}");
        }

        foreach (var item in result.Skipped)
        {
            (item.NeedsAttention ? error : output).WriteLine($"{(item.NeedsAttention ? "Attention: not" : "Not")} renewed: {Describe(item.Path, item.Place)}. {item.Reason}");
        }

        output.WriteLine($"{result.Renewed.Count} renewed, {result.Skipped.Count} not{(request.IsDryRun ? ". Nothing was changed, because this is a dry run" : "")}");
        return result.Skipped.Any(x => x.NeedsAttention) ? LinkCommand.DoneWithProblems : LinkCommand.Done;
    }

    /// <summary>In UTC, as everything that the commands write.</summary>
    public static string FormatDay(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Describe(string path, string? place) => place == null ? path : $"{path} in {place}";
}
