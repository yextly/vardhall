namespace Yextly.Vardhall.Plugins;

/// <summary>How long nobody has to confirm what a maker fixed.</summary>
public static class FixesAge
{
    /// <summary>A maker can withdraw a fix. After this time without an answer, nothing is a false alarm because of it. The question can say another one.</summary>
    public static readonly TimeSpan Default = TimeSpan.FromDays(7);
}
