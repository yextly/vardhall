using System.CommandLine;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;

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
        var hub = DependencyTrackConnection.CreateOption();

        var command = new Command("affected", "Lists the builds and environments that contain a vulnerability") { name, hub };
        command.SetAction((result, cancellationToken) => RunAsync(result.GetRequiredValue(name), result.GetRequiredValue(hub), cancellationToken));
        return command;
    }

    private static async Task<int> RunAsync(string name, string address, CancellationToken cancellationToken)
    {
        try
        {
            using var connection = DependencyTrackConnection.Open(address);
            return await RunAsync(new VulnerabilitySearch(connection.Client, connection.Hub), name, Console.Out, Console.Error, cancellationToken).ConfigureAwait(false);
        }
        catch (HubException ex)
        {
            Console.Error.WriteLine($"Nothing was searched. {ex.Message}");
            return Failed;
        }
    }

    public static async Task<int> RunAsync(VulnerabilitySearch search, string name, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        name = name.Trim();
        if (name.Length == 0)
        {
            error.WriteLine("Nothing was searched. The number of the vulnerability is empty.");
            return Failed;
        }

        AffectedBuilds result;
        try
        {
            result = await search.FindAsync(name, cancellationToken).ConfigureAwait(false);
        }
        catch (HubException ex)
        {
            error.WriteLine($"The search is not complete, so its result is not shown. {ex.Message}");
            return Failed;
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
            output.WriteLine($"{build}: {DescribeUsage(build, GetEnvironments(build, result), [.. result.Bundles[build.Uuid]])}");
        }

        var environments = result.Builds.SelectMany(x => GetEnvironments(x, result)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
        output.WriteLine(result.Builds.Count == 0
            ? "It was found in no active build."
            : $"{result.Builds.Count} builds, {environments.Count} environments{(environments.Count == 0 ? "" : $": {string.Join(", ", environments)}")}");

        if (result.InactiveBuilds.Count > 0)
        {
            output.WriteLine($"{result.InactiveBuilds.Count} obsolete builds contain it too: {string.Join(", ", result.InactiveBuilds.Take(MaximumObsolete))}{(result.InactiveBuilds.Count > MaximumObsolete ? ", ..." : "")}");
        }

        output.WriteLine("Not included: findings that somebody suppressed, what the hub could not check, and projects that this key may not see.");
        if (result.Builds.Any(x => x.IsApplication))
        {
            output.WriteLine("An application can also be installed without a bundle. The hub does not know where.");
        }

        return Done;
    }

    private static string DescribeUsage(HubProject build, List<string> environments, IReadOnlyList<HubProject> bundles)
    {
        var usage = environments.Count > 0 ? string.Join(", ", environments)
            : build.IsContainer ? "not marked as in use"
            : bundles.Count > 0 ? "in no container marked as in use"
            : "in no bundle, so where it runs is not known";

        var active = bundles.Where(x => x.IsActive).Select(x => x.ToString()).Order(StringComparer.Ordinal).ToList();
        return active.Count > 0 ? $"{usage} (delivered by {string.Join(", ", active)})" : usage;
    }

    private static List<string> GetEnvironments(HubProject build, AffectedBuilds result) =>
        [.. build.Tags.Where(UsagePlanner.IsEnvironmentTag)
            .Concat(result.ContainerTags[build.Uuid])
            .Select(x => x[UsagePlanner.TagPrefix.Length..])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)];
}
