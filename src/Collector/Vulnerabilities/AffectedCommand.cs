using System.CommandLine;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.Collector.Vulnerabilities;

internal static class AffectedCommand
{
    public const int Done = 0;
    public const int Failed = 1;

    /// <summary>The hub does not know the vulnerability, so nothing can be said about it.</summary>
    public const int Unknown = 2;

    private const int MaximumObsolete = 10;

    public static Command Create()
    {
        var name = new Argument<string>("vulnerability")
        {
            Description = "Its number, such as CVE-2026-1000 or a GHSA number",
        };
        var hub = VardhallConnection.CreateOption("Reading");

        var command = new Command("affected", "Lists the builds and environments that contain a vulnerability") { name, hub };
        command.SetAction((result, cancellationToken) => RunAsync(result.GetRequiredValue(name), result.GetRequiredValue(hub), cancellationToken));
        return command;
    }

    private static async Task<int> RunAsync(string name, string address, CancellationToken cancellationToken)
    {
        try
        {
            using var connection = VardhallConnection.Open(address);
            return await RunAsync(connection.Client, name, Console.Out, Console.Error, cancellationToken).ConfigureAwait(false);
        }
        catch (HubException ex)
        {
            Console.Error.WriteLine($"Nothing was searched. {ex.Message}");
            return Failed;
        }
    }

    public static async Task<int> RunAsync(VardhallClient hub, string name, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        name = name.Trim();
        if (name.Length == 0)
        {
            error.WriteLine("Nothing was searched. The number of the vulnerability is empty.");
            return Failed;
        }

        AffectedResult result;
        try
        {
            result = await hub.FindAffectedAsync(name, cancellationToken).ConfigureAwait(false);
        }
        catch (HubException ex)
        {
            error.WriteLine($"The search is not complete, so its result is not shown. {ex.Message}");
            return Failed;
        }

        if (result.NotAsked.Count > 0)
        {
            error.WriteLine($"Not asked, so more builds can be affected: {string.Join(", ", result.NotAsked)}. The page \"Plugins\" says why.");
        }

        if (result.Names.Count == 0)
        {
            error.WriteLine($"The hub does not know {name}. This does not mean that nothing is affected. Check the number, or search for another name of it.");
            return Unknown;
        }

        if (result.Names.Count > 1)
        {
            output.WriteLine($"{result.Names[0]} is also {string.Join(", ", result.Names.Skip(1).Order(StringComparer.Ordinal))}");
        }

        foreach (var build in result.Builds)
        {
            output.WriteLine($"{build.Build}: {DescribeUsage(build)}");
        }

        var environments = result.Builds.SelectMany(x => x.Environments).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
        output.WriteLine(result.Builds.Count == 0
            ? "It was found in no active build."
            : $"{result.Builds.Count} builds, {environments.Count} environments{(environments.Count == 0 ? "" : $": {string.Join(", ", environments)}")}");

        if (result.ObsoleteBuilds.Count > 0)
        {
            output.WriteLine($"{result.ObsoleteBuilds.Count} obsolete builds contain it too: {string.Join(", ", result.ObsoleteBuilds.Take(MaximumObsolete))}{(result.ObsoleteBuilds.Count > MaximumObsolete ? ", ..." : "")}");
        }

        output.WriteLine("Not included: vulnerabilities that somebody suppressed, what the hub could not check, and builds that the inventory does not show to Vardhall.");
        if (result.Builds.Any(x => !x.IsContainer && !x.IsCluster && !x.IsVm))
        {
            output.WriteLine("An application can also run outside of the containers that the hub knows.");
        }

        return Done;
    }

    private static string DescribeUsage(AffectedBuild build)
    {
        var usage = build.Environments.Count > 0 ? string.Join(", ", build.Environments)
            : build.IsVm ? "in no known environment"
            : build.IsContainer || build.IsCluster ? "not marked as in use"
            : build.IsShipped ? "in no container marked as in use"
            : "in no known container, so where it runs is not known";

        return build.Bundles.Count > 0 ? $"{usage} (delivered by {string.Join(", ", build.Bundles)})" : usage;
    }
}
