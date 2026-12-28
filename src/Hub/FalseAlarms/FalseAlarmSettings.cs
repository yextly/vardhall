using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.FalseAlarms;

/// <summary>What each check does. All of them are on when nobody says anything.</summary>
internal sealed record FalseAlarmSettings(IReadOnlyDictionary<FalseAlarmCheck, CheckMode> Modes)
{
    public const string Section = "false-alarms";

    private static readonly Dictionary<string, FalseAlarmCheck> _names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ubuntu-fixed"] = FalseAlarmCheck.UbuntuFixed,
        ["dotnet-previews"] = FalseAlarmCheck.DotNetPreviews,
    };

    private static readonly Dictionary<string, CheckMode> _modes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["on"] = CheckMode.On,
        ["count"] = CheckMode.Count,
        ["off"] = CheckMode.Off,
    };

    /// <exception cref="WebHostException">There is no such check or mode. A typing error must not turn a check on again.</exception>
    public static FalseAlarmSettings Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(Section);
        if (section.Value != null)
        {
            throw new WebHostException($"--{Section} needs the name of a check, such as --{Section}:{_names.Keys.First()}=count.");
        }

        var modes = _names.Values.ToDictionary(x => x, _ => CheckMode.On);
        foreach (var item in section.GetChildren())
        {
            if (!_names.TryGetValue(item.Key, out var check))
            {
                throw new WebHostException($"--{Section}:{item.Key} is no check for false alarms. There are {string.Join(" and ", _names.Keys)}.");
            }

            modes[check] = _modes.TryGetValue(item.Value?.Trim() ?? "", out var mode) ? mode : throw new WebHostException($"--{Section}:{item.Key} needs one of {string.Join(", ", _modes.Keys)}.");
        }

        return new FalseAlarmSettings(modes);
    }
}
