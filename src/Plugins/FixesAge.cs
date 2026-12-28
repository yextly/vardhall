namespace Yextly.Vardhall.Plugins;

/// <summary>How long nobody has to confirm what a maker fixed.</summary>
public static class FixesAge
{
    /// <summary>A maker can withdraw a fix. After this time without an answer, nothing is a false alarm because of it.</summary>
    public static readonly TimeSpan Maximum = TimeSpan.FromDays(7);
}
