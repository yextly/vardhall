namespace Yextly.Vardhall.Web.Client.Contracts;

/// <summary>How a false alarm is recognized.</summary>
public enum FalseAlarmCheck
{
    /// <summary>Canonical fixed it in this version of an Ubuntu package, or in an earlier one.</summary>
    UbuntuFixed,

    /// <summary>Only previews of this version of .NET have it.</summary>
    DotNetPreviews,
}

public enum CheckMode
{
    /// <summary>A false alarm is not open any more.</summary>
    On,

    /// <summary>It stays open, and the pages say that it is probably one.</summary>
    Count,
    Off,
}

/// <summary>One check, as the installation uses it.</summary>
/// <param name="Closed">How many false alarms it recognized. Null when the vulnerabilities are not known.</param>
/// <param name="Open">How many of its false alarms stay open, because attackers use them, an answer of a plugin is missing or too old, or the mode is to count only.</param>
/// <param name="Unknown">How many of the open ones stay open because no source says whether attackers use them.</param>
public sealed record FalseAlarmCheckStatus(FalseAlarmCheck Check, CheckMode Mode, int? Closed, int? Open, int Unknown = 0)
{
    /// <summary>How many of the open ones stay open only because an answer of a plugin that can know vulnerabilities is missing or too old.</summary>
    public int HeldBack { get; init; }
}

/// <summary>Why a finding is a false alarm.</summary>
/// <param name="Text">What the maker says, and what is installed.</param>
/// <param name="Link">Where the maker says it. Null when there is none.</param>
/// <param name="Plugin">The name of the plugin with the data.</param>
public sealed record FalseAlarmEvidence(FalseAlarmCheck Check, string Text, string? Link, string Plugin);
