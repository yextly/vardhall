using System.Globalization;
using V1 = Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>A platform, with everything that it removes.</summary>
/// <param name="Id">The id of its plugin.</param>
/// <param name="Name">The name of its plugin.</param>
/// <param name="Prefix">What the package URL of each of its parts starts with.</param>
/// <param name="Retirements">What goes away.</param>
/// <param name="Problems">What is missing or old in it, in words for the reader of a page.</param>
/// <param name="Stamp">The same for the same content.</param>
internal sealed record Platform(string Id, string Name, string Prefix, IReadOnlyList<Retirement> Retirements, IReadOnlyList<string> Problems, string Stamp)
{
    /// <summary>When the entries were last confirmed. Null for an answer that was not kept yet.</summary>
    public DateTimeOffset? ConfirmedAt { get; init; }
}

/// <summary>The moment of a change: the first release with it, or the last day before it.</summary>
internal sealed record Milestone(Version? Release, DateOnly? Day)
{
    /// <returns>Null when nothing is said.</returns>
    /// <exception cref="FormatException">It is no release and no day.</exception>
    public static Milestone? Create(V1.Milestone? milestone) => milestone?.WhenCase switch
    {
        null => null,
        V1.Milestone.WhenOneofCase.Release => new Milestone(KubernetesRelease.Parse(milestone.Release) ?? throw new FormatException("A release is no version."), null),
        V1.Milestone.WhenOneofCase.Day => new Milestone(null, DateOnly.ParseExact(milestone.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture)),
        _ => throw new FormatException("A milestone has no release and no day."),
    };

    /// <param name="lowest">The lowest release that somebody runs. Null when it is not known, and then no release has come.</param>
    /// <param name="today">In UTC.</param>
    public bool HasPassed(Version? lowest, DateOnly today) => Release != null ? Release <= lowest : Day < today;
}

/// <summary>A part of a platform that goes away.</summary>
internal sealed record Retirement
{
    /// <summary>The id of the platform.</summary>
    public required string Platform { get; init; }

    /// <summary>The package URL of the components with it.</summary>
    public required string Purl { get; init; }

    public required string Name { get; init; }

    public required bool IsOnlyPossible { get; init; }

    public Milestone? Deprecated { get; init; }

    /// <summary>Null when no end is announced.</summary>
    public Milestone? Retired { get; init; }

    public required string Replacement { get; init; }

    public Milestone? ReplacementSince { get; init; }

    public string? Link { get; init; }

    /// <exception cref="FormatException">Something in it makes no sense.</exception>
    public static Retirement Create(string platform, string prefix, V1.Retirement retirement)
    {
        ArgumentNullException.ThrowIfNull(retirement);

        if ((retirement.Id.Length == 0) || (retirement.Name.Length == 0) || !retirement.Purl.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new FormatException("Something that goes away has no id, no name, or a package URL of another platform.");
        }

        return new Retirement
        {
            Platform = platform,
            Purl = retirement.Purl,
            Name = retirement.Name,
            IsOnlyPossible = retirement.IsOnlyPossible,
            Deprecated = Milestone.Create(retirement.Deprecated),
            Retired = Milestone.Create(retirement.Retired),
            Replacement = retirement.Replacement,
            ReplacementSince = Milestone.Create(retirement.ReplacementSince),
            Link = SupportProduct.ReadLink(retirement.Link),
        };
    }
}
