using Yextly.Vardhall.Plugins;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>Which plugins to use, from what the user gave to the host.</summary>
internal sealed record PluginSettings
{
    public const string AddressesOption = "plugins";
    public const string AllowOption = "allow-names-outside";

    /// <summary>One for each container.</summary>
    public required IReadOnlyList<Uri> Addresses { get; init; }

    public required string Key { get; init; }

    /// <summary>The ids of the plugins that may give names of components to a service outside.</summary>
    public required IReadOnlySet<string> AllowedOutside { get; init; }

    /// <exception cref="WebHostException">An address is missing or wrong.</exception>
    /// <exception cref="PluginException">There is no usable key.</exception>
    public static PluginSettings Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var addresses = Split(configuration[AddressesOption]).Select(Parse).ToList();
        if (addresses.Count == 0)
        {
            throw new WebHostException($"The address of a plugin is missing. Add --{AddressesOption} http://127.0.0.1:5100, or several with a comma between them.");
        }

        if (addresses.Distinct().Count() != addresses.Count)
        {
            throw new WebHostException($"--{AddressesOption} has the same address twice.");
        }

        return new PluginSettings
        {
            Addresses = addresses,
            Key = PluginServer.ReadKey(),
            AllowedOutside = Split(configuration[AllowOption]).ToHashSet(StringComparer.Ordinal),
        };
    }

    private static string[] Split(string? text) => text?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    // The messages do not repeat the address, because a password in it would end in a log
    private static Uri Parse(string address) =>
        !Uri.TryCreate(address, UriKind.Absolute, out var uri) || (uri.Scheme is not ("https" or "http")) ? throw new WebHostException("The address of a plugin has to start with https:// or http://.")
        : (uri.UserInfo.Length > 0) || (uri.PathAndQuery != "/") || (uri.Fragment.Length > 0) ? throw new WebHostException("The address of a plugin has only a name and a port, such as http://127.0.0.1:5100.")
        : uri;
}
