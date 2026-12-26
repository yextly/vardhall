using System.Globalization;

namespace Yextly.Vardhall.Web.SignIn;

internal sealed record SignInSettings
{
    public const string ProvidersOption = "sign-in";
    public const string SecondFactorOption = "second-factor";
    public const string AuditDaysOption = "audit-days";

    /// <summary>A variable and not an option, because other programs can read the options of a process, and it has a password.</summary>
    public const string DatabaseVariable = "VARDHALL_DATABASE";

    private const string None = "none";
    private const int DefaultAuditDays = 90;
    private const int MaximumAuditDays = 3650;

    public required IReadOnlyList<string> Providers { get; init; }

    public required bool NeedsSecondFactor { get; init; }

    public required int AuditDays { get; init; }

    public required string? Database { get; init; }

    /// <summary>False only for a test on one computer.</summary>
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

        var needsSecondFactor = ReadBoolean(configuration, SecondFactorOption, true);
        if (!environment.IsDevelopment() && (isOff || !needsSecondFactor))
        {
            throw new WebHostException($"This installation counts as production, so it needs a sign-in with a second factor. Only a test installation can go without, with --environment {Environments.Development}.");
        }

        var database = configuration[DatabaseVariable];
        return isOff || !string.IsNullOrWhiteSpace(database)
            ? new SignInSettings
            {
                Providers = isOff ? [] : providers,
                NeedsSecondFactor = needsSecondFactor,
                AuditDays = ReadAuditDays(configuration),
                Database = isOff ? null : database,
            }
            : throw new WebHostException($"The accounts need a PostgreSQL database. Set the environment variable {DatabaseVariable} to its connection string.");
    }

    public static bool ReadBoolean(IConfiguration configuration, string option, bool whenMissing) => configuration[option] switch
    {
        null => whenMissing,
        { } text when bool.TryParse(text, out var result) => result,
        _ => throw new WebHostException($"--{option} has to be true or false."),
    };

    private static int ReadAuditDays(IConfiguration configuration) => configuration[AuditDaysOption] switch
    {
        null => DefaultAuditDays,
        { } text when int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days is >= 1 and <= MaximumAuditDays => days,
        _ => throw new WebHostException($"--{AuditDaysOption} has to be a number from 1 to {MaximumAuditDays}."),
    };
}
