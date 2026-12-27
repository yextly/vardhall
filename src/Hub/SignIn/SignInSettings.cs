using System.Globalization;
using System.Net;

namespace Yextly.Vardhall.Hub.SignIn;

internal sealed record SignInSettings
{
    public const string ProvidersOption = "sign-in";
    public const string TestModeOption = "test-mode";
    public const string AuditDaysOption = "audit-days";
    public const string ProxyNetworkOption = "proxy-network";

    /// <summary>A variable and not an option, because other programs can read the options of a process, and it has a password.</summary>
    public const string DatabaseVariable = "VARDHALL_DATABASE";

    private const string None = "none";
    private const int DefaultAuditDays = 90;
    private const int MaximumAuditDays = 3650;

    // A larger network is a mistake, and would let everybody choose an address
    private const int ShortestPrefix = 8;

    public required IReadOnlyList<string> Providers { get; init; }

    /// <summary>False only in test mode. That can be on another computer or in a container, because the password is still needed.</summary>
    public required bool NeedsSecondFactor { get; init; }

    public required int AuditDays { get; init; }

    public required string? Database { get; init; }

    /// <summary>Where the proxies are that say who a request is from. Without one, nobody is believed.</summary>
    public required IReadOnlyList<IPNetwork> ProxyNetworks { get; init; }

    /// <summary>False only for a test on one computer. Such an installation must not be reachable from another one.</summary>
    public bool IsOn => Providers.Count > 0;

    public static SignInSettings Read(IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var text = configuration[ProvidersOption] ?? LocalProvider.ProviderName;
        var providers = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToList();
        if (providers.Count == 0)
        {
            throw new WebHostException($"--{ProvidersOption} names no way to sign in. Use --{ProvidersOption} {LocalProvider.ProviderName}.");
        }

        var isOff = providers is [None];
        if (!isOff && providers.Contains(None))
        {
            throw new WebHostException($"--{ProvidersOption} {None} cannot be used together with a provider.");
        }

        var needsSecondFactor = !ReadBoolean(configuration, TestModeOption, false);
        if (isOff && !environment.IsDevelopment())
        {
            throw new WebHostException($"This installation counts as production, so it needs a sign-in. Only a test on one computer can go without, with --environment {Environments.Development}.");
        }

        var database = configuration[DatabaseVariable];
        return isOff || !string.IsNullOrWhiteSpace(database)
            ? new SignInSettings
            {
                Providers = isOff ? [] : providers,
                NeedsSecondFactor = needsSecondFactor,
                AuditDays = ReadAuditDays(configuration),
                Database = isOff ? null : database,
                ProxyNetworks = ReadProxyNetworks(configuration),
            }
            : throw new WebHostException($"The accounts need a PostgreSQL database. Set the environment variable {DatabaseVariable} to its connection string.");
    }

    public static bool ReadBoolean(IConfiguration configuration, string option, bool whenMissing) => configuration[option] switch
    {
        null => whenMissing,
        { } text when bool.TryParse(text, out var result) => result,
        _ => throw new WebHostException($"--{option} has to be true or false."),
    };

    private static List<IPNetwork> ReadProxyNetworks(IConfiguration configuration)
    {
        var networks = new List<IPNetwork>();
        foreach (var text in (configuration[ProxyNetworkOption] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            networks.Add(IPNetwork.TryParse(text, out var network) && (network.PrefixLength >= ShortestPrefix)
                ? network
                : throw new WebHostException($"--{ProxyNetworkOption} has to be the network of the proxy, such as 192.0.2.0/24, or 192.0.2.10/32 for one address. The number at the end is {ShortestPrefix} or more."));
        }

        return networks;
    }

    private static int ReadAuditDays(IConfiguration configuration) => configuration[AuditDaysOption] switch
    {
        null => DefaultAuditDays,
        { } text when int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days is >= 1 and <= MaximumAuditDays => days,
        _ => throw new WebHostException($"--{AuditDaysOption} has to be a number from 1 to {MaximumAuditDays}."),
    };
}
