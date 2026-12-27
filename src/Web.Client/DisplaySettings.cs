using System.Globalization;
using Microsoft.JSInterop;

namespace Yextly.Vardhall.Web.Client;

/// <summary>What the reader chose for times and colors. The browser keeps it.</summary>
public sealed class DisplaySettings(IJSRuntime script)
{
    public const string SystemTheme = "system";

    private const string UtcTime = "utc";
    private const string LocalTime = "local";

    /// <summary>What can be chosen, and its name.</summary>
    public static IReadOnlyList<(string Value, string Name)> Themes { get; } = [(SystemTheme, "System"), ("light", "Light"), ("dark", "Dark")];

    public string Theme { get; private set; } = SystemTheme;

    /// <summary>Otherwise moments are shown in the time zone of the browser. Days are the same in both.</summary>
    public bool UsesUtc { get; private set; }

    public event Action? Changed;

    public async Task LoadAsync()
    {
        UsesUtc = await ReadAsync("time").ConfigureAwait(true) == UtcTime;
        Theme = await ReadAsync("theme").ConfigureAwait(true) is { } theme && Themes.Any(x => x.Value == theme) ? theme : SystemTheme;
    }

    public Task UseUtcAsync(bool value)
    {
        UsesUtc = value;
        Changed?.Invoke();
        return WriteAsync("time", value ? UtcTime : LocalTime);
    }

    public Task UseThemeAsync(string theme)
    {
        Theme = theme;
        Changed?.Invoke();
        return WriteAsync("theme", theme);
    }

    /// <summary>A moment as the reader chose it.</summary>
    public string Format(DateTimeOffset value, bool withSeconds = true) => Format(value, UsesUtc, withSeconds);

    /// <summary>The same moment in the way that the reader did not choose.</summary>
    public string FormatOther(DateTimeOffset value) => Format(value, !UsesUtc, withSeconds: true);

    // Only UTC needs a name, because everything else on the page is then local
    private static string Format(DateTimeOffset value, bool isUtc, bool withSeconds)
    {
        var text = (isUtc ? value.ToUniversalTime() : value.ToLocalTime()).ToString(withSeconds ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        return isUtc ? $"{text} UTC+00:00" : text;
    }

    private async Task<string?> ReadAsync(string name)
    {
        try
        {
            return await script.InvokeAsync<string?>("vardhallDisplay.get", name).ConfigureAwait(true);
        }
        catch (JSException)
        {
            // Then the usual choice counts
            return null;
        }
    }

    private async Task WriteAsync(string name, string value)
    {
        try
        {
            await script.InvokeVoidAsync("vardhallDisplay.set", name, value).ConfigureAwait(true);
        }
        catch (JSException)
        {
            // Then the choice lasts until the page is closed
        }
    }
}
