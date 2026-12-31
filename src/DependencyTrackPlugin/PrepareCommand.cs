using System.CommandLine;
using Yextly.Vardhall.Collector;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;

namespace Yextly.Vardhall.DependencyTrackPlugin;

/// <summary>Prepares a Dependency-Track that is only for Vardhall, before the plugin starts.</summary>
internal static class PrepareCommand
{
    public const string PasswordVariable = "VARDHALL_DEPENDENCY_TRACK_PASSWORD";

    private const string Name = "prepare";
    private const int Failed = 1;

    public static bool IsCommand(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return (args.Count > 0) && (args[0] == Name);
    }

    public static RootCommand Create()
    {
        var address = new Option<string>($"--{PluginWebHost.AddressOption}")
        {
            Description = $"The address of Dependency-Track. The password for its account \"{Preparation.Administrator}\" comes from the environment variable {PasswordVariable}",
            Required = true,
        };
        var settings = new Option<FileInfo>("--settings")
        {
            Description = "The JSON file with the settings, such as config/dependency-track.json",
            Required = true,
        };
        var keyFile = new Option<FileInfo>($"--{PluginWebHost.KeyFileOption}")
        {
            Description = "Where the key for the plugin is written",
            Required = true,
        };

        var command = new RootCommand("Sets the password of a new Dependency-Track, applies the settings, and makes a new key for the plugin") { address, settings, keyFile };
        command.SetAction((result, cancellationToken) => RunAsync(result.GetRequiredValue(address), result.GetRequiredValue(settings), result.GetRequiredValue(keyFile), cancellationToken));
        return command;
    }

    private static async Task<int> RunAsync(string address, FileInfo settings, FileInfo keyFile, CancellationToken cancellationToken)
    {
        try
        {
            // A redirect could send the password to another server
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            var preparation = new Preparation(client, ConnectionSettings.ParseAddress("Dependency-Track", address), ReadPassword(), TimeProvider.System, Console.Out, Console.Error);
            await preparation.RunAsync(settings, keyFile, cancellationToken).ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex) when (ex is HubException or CollectionException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Dependency-Track is not prepared, so the plugin does not start. {ex.Message}");
            return Failed;
        }
    }

    private static string ReadPassword()
    {
        // A password read from a file often ends with a new line
        var password = Environment.GetEnvironmentVariable(PasswordVariable)?.Trim();
        return !string.IsNullOrEmpty(password) && (password != Preparation.FirstPassword)
            ? password
            : throw new HubException($"The environment variable {PasswordVariable} needs a password that is not the one of a new Dependency-Track.");
    }
}
