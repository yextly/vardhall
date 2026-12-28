using System.Text.RegularExpressions;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.FixedVersionsPlugin;

internal static partial class PluginWebHost
{
    public const string UbuntuOption = "ubuntu-security";
    public const string UbuntuReleasesOption = "ubuntu-releases";
    public const string DotNetOption = "dotnet-metadata";
    public const string DotNetReleasesOption = "dotnet-releases";

    private const string DefaultUbuntu = "https://security-metadata.canonical.com/oval/";
    private const string DefaultUbuntuReleases = "jammy,noble,resolute";
    private const string DefaultDotNet = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/";
    private const string DefaultDotNetReleases = "8.0,9.0,10.0,11.0";

    /// <summary>A plugin of its own, so each of the two makers can fail or be old without the other.</summary>
    public static PluginDescription Ubuntu => new()
    {
        Id = "ubuntu-security",
        Name = "Ubuntu security data",
        ContractVersion = PluginServer.ContractVersion,
        Kinds = { PluginKind.Fixes },
    };

    public static PluginDescription DotNet => new()
    {
        Id = "dotnet-releases",
        Name = ".NET releases",
        ContractVersion = PluginServer.ContractVersion,
        Kinds = { PluginKind.Fixes },
    };

    /// <param name="args">The options of the user.</param>
    /// <param name="configure">Changes the services. For tests.</param>
    public static WebApplication Create(string[] args, Action<IServiceCollection>? configure = null)
    {
        var app = PluginServer.Create(
            args,
            [Ubuntu, DotNet],
            services =>
            {
                services.AddSingleton(TimeProvider.System);
                services.AddSingleton(_ => DailySource.CreateHandler());
                services.AddSingleton(CreateSources);
                configure?.Invoke(services);
            },
            endpoints => endpoints.MapGrpcService<FixesService>());

        // Fails now and not at the first request, when an option is wrong
        app.Services.GetRequiredService<ReleaseSources>();
        return app;
    }

    private static ReleaseSources CreateSources(IServiceProvider services)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var ubuntu = ReadFolder(UbuntuOption, configuration, DefaultUbuntu);
        var dotNet = ReadFolder(DotNetOption, configuration, DefaultDotNet);

        ReleaseSource Create(string name, Uri address, Func<byte[], IReadOnlyList<PackageFixes>> read) => new(name, new DailySource<PackageFixes>(
            name,
            address,
            read,
            DailySource.CreateClient(services.GetRequiredService<HttpMessageHandler>(), TimeSpan.FromMinutes(3)),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DailySource).FullName!)));

        return new ReleaseSources(new Dictionary<string, IReadOnlyList<ReleaseSource>>(StringComparer.Ordinal)
        {
            [Ubuntu.Id] = [.. ReadReleases(UbuntuReleasesOption, configuration, DefaultUbuntuReleases, Codename())
                .Select(x => Create($"{Ubuntu.Name} for {x}", new Uri(ubuntu, $"com.ubuntu.{x}.cve.oval.xml.bz2"), file => UbuntuReader.Read(file, x)))],
            [DotNet.Id] = [.. ReadReleases(DotNetReleasesOption, configuration, DefaultDotNetReleases, Channel())
                .Select(x => Create($"{DotNet.Name} {x}", new Uri(dotNet, $"{x}/releases.json"), DotNetReader.Read))],
        });
    }

    // Otherwise the last part of the address would be replaced, and not extended
    private static Uri ReadFolder(string option, IConfiguration configuration, string example) =>
        new($"{DailySource.ReadAddress(option, configuration[option], example).AbsoluteUri.TrimEnd('/')}/");

    // They become a part of an address
    private static List<string> ReadReleases(string option, IConfiguration configuration, string example, Regex pattern)
    {
        List<string> releases = [.. (configuration[option] ?? example).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal)];
        return (releases.Count > 0) && releases.TrueForAll(x => pattern.IsMatch(x)) ? releases : throw new PluginException($"--{option} needs a list such as {example}.");
    }

    [GeneratedRegex(@"\A[a-z]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex Codename();

    [GeneratedRegex(@"\A\d+\.\d+\z", RegexOptions.CultureInvariant)]
    private static partial Regex Channel();
}
