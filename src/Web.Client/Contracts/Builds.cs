namespace Yextly.Vardhall.Web.Client.Contracts;

public enum CheckResult
{
    /// <summary>Checked, and nothing was found.</summary>
    Clean,
    Found,

    /// <summary>Found, and somebody decided about all of it.</summary>
    Decided,

    /// <summary>Found, and all of it is a false alarm, or decided.</summary>
    FalseAlarm,

    /// <summary>Found, and an exception covers at least one. The others are decided or false alarms.</summary>
    Covered,

    /// <summary>Found, and a rule sets at least one aside. The others are covered, decided or false alarms.</summary>
    SetAside,
    NotChecked,
    NotIdentified,

    /// <summary>Nobody outside could know it, such as a project of the user.</summary>
    NoPublicSource,

    /// <summary>The findings of the hub, or what it could not check, could not be read.</summary>
    Unknown,
}

public sealed record BuildDetail
{
    public required BuildLink Build { get; init; }

    public required bool IsLatest { get; init; }

    public required IReadOnlyList<string> Lines { get; init; }

    /// <summary>Somebody retired it.</summary>
    public required bool IsClosed { get; init; }

    public DateTimeOffset? ImportedAt { get; init; }

    /// <summary>When the hub last looked for vulnerabilities in it. Null when it never did.</summary>
    public DateTimeOffset? AnalyzedAt { get; init; }

    /// <summary>Whether any source looked at the last SBOM.</summary>
    public bool IsAnalyzed { get; init; }

    /// <summary>The sources that did not look at it, while another one did.</summary>
    public IReadOnlyList<string> NotCheckedBy { get; init; } = [];

    public required IReadOnlyList<string> Environments { get; init; }

    /// <summary>For a bundle: what each container ships.</summary>
    public required IReadOnlyList<BundleContent> Contents { get; init; }

    /// <summary>For an application or a container: the bundles that deliver it.</summary>
    public required IReadOnlyList<BuildLink> Bundles { get; init; }

    /// <summary>For an application: the containers that ship it. For a container: the applications inside.</summary>
    public required IReadOnlyList<BuildLink> Related { get; init; }

    /// <summary>Empty for a bundle, because its content has SBOMs of its own.</summary>
    public required IReadOnlyList<ComponentRow> Components { get; init; }

    /// <summary>The different open findings. Null when they are not known, and for a bundle.</summary>
    public int? OpenFindings { get; init; }

    /// <summary>Null for a cluster, for an inactive build, and when it is not known.</summary>
    public BuildTimes? Times { get; init; }

    /// <summary>Null when no support dates are known.</summary>
    public BuildSupport? Support { get; init; }

    /// <summary>What it uses of a platform and goes away, such as an API of Kubernetes.</summary>
    public IReadOnlyList<BuildPlatform> Platforms { get; init; } = [];

    public Comparison? Comparison { get; init; }

    /// <summary>Only for a VM.</summary>
    public VmDetail? Vm { get; init; }

    /// <summary>An earlier build, when this one has far fewer components. Null when it does not, and when nobody knows.</summary>
    public ShorterSbom? Shorter { get; init; }
}

/// <summary>An SBOM can become short because what creates it is broken. Then vulnerabilities are missing, and it looks like progress.</summary>
/// <param name="Before">The last build of the same product before it that was not short itself.</param>
/// <param name="ComponentsBefore">How many different components that one has.</param>
/// <param name="Components">How many this one has.</param>
public sealed record ShorterSbom(BuildLink Before, int ComponentsBefore, int Components);

public sealed record BundleContent
{
    public required BuildLink Container { get; init; }

    public required IReadOnlyList<BuildLink> Applications { get; init; }
}

public sealed record ComponentRow
{
    public required string Name { get; init; }

    public required string Version { get; init; }

    public string? Purl { get; init; }

    public required CheckResult Result { get; init; }

    /// <summary>The worst open finding.</summary>
    public Rating? Rating { get; init; }

    /// <summary>The open ones.</summary>
    public required IReadOnlyList<ComponentFinding> Findings { get; init; }

    public IReadOnlyList<ComponentFinding> Decided { get; init; } = [];

    public IReadOnlyList<ComponentFinding> FalseAlarms { get; init; } = [];

    /// <summary>What an exception covers everywhere the build is used.</summary>
    public IReadOnlyList<ComponentFinding> Covered { get; init; } = [];

    /// <summary>What a rule sets aside.</summary>
    public IReadOnlyList<ComponentFinding> SetAside { get; init; } = [];
}

/// <param name="Vulnerability">Its number.</param>
/// <param name="Component">Together with the number it identifies the finding.</param>
public sealed record ComponentFinding(string Vulnerability, string Component)
{
    /// <summary>The names of the rules that set it aside, or mark it as urgent when it is open.</summary>
    public IReadOnlyList<string> Rules { get; init; } = [];
}

/// <summary>What changes for the environments that move from the version most of them use to this one.</summary>
public sealed record Comparison
{
    public required BuildLink With { get; init; }

    public required IReadOnlyList<ChangedComponent> Changes { get; init; }

    /// <summary>The vulnerabilities that go away. Null when the findings are not known for both.</summary>
    public required IReadOnlyList<string>? Fixed { get; init; }

    public required IReadOnlyList<string>? Introduced { get; init; }
}

public sealed record ChangedComponent
{
    public required string Name { get; init; }

    /// <summary>Empty when it was not used.</summary>
    public required IReadOnlyList<string> Before { get; init; }

    /// <summary>Empty when it is not used any more.</summary>
    public required IReadOnlyList<string> After { get; init; }
}
