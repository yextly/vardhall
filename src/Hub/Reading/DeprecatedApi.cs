using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Kubernetes;
using Yextly.Vardhall.Web.Client.Contracts;
using V1 = Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>One version of an API that Kubernetes removes, or wants to.</summary>
internal sealed record DeprecatedApi
{
    /// <summary>The package URL that "vardhall apis" gives it.</summary>
    public required string Key { get; init; }

    /// <summary>As people write it, such as policy/v1beta1 PodDisruptionBudget.</summary>
    public required string Name { get; init; }

    public required string Kind { get; init; }

    public Version? DeprecatedIn { get; init; }

    /// <summary>The first release without it. Null when no removal is announced.</summary>
    public Version? RemovedIn { get; init; }

    public required string Replacement { get; init; }

    public Version? ReplacementSince { get; init; }

    public static bool IsApi(ComponentName component) => component.Purl?.StartsWith(KubernetesApi.PurlPrefix, StringComparison.OrdinalIgnoreCase) == true;

    /// <exception cref="FormatException">Something in it makes no sense.</exception>
    public static DeprecatedApi Create(V1.DeprecatedApi api)
    {
        ArgumentNullException.ThrowIfNull(api);

        if ((api.Version.Length == 0) || (api.Kind.Length == 0))
        {
            throw new FormatException("An API has no version or no kind.");
        }

        var name = new KubernetesApi(api.Group, api.Version, api.Kind);
        return new DeprecatedApi
        {
            Key = name.Purl,
            Name = name.ToString(),
            Kind = api.Kind,
            DeprecatedIn = ReadRelease(api.DeprecatedIn),
            RemovedIn = ReadRelease(api.RemovedIn),
            Replacement = api.Replacement,
            ReplacementSince = ReadRelease(api.ReplacementSince),
        };
    }

    /// <param name="lowest">The lowest release that somebody runs. Null when nobody said it, and then nothing is called gone.</param>
    public ApiState GetState(Version? lowest) =>
        RemovedIn == null ? ApiState.Deprecated
        : (lowest != null) && (RemovedIn <= lowest) ? ApiState.Gone
        : ApiState.Leaving;

    /// <summary>Reads a release such as 1.33, v1.33 or 1.33.4. A fix never removes an API, so its number is left out.</summary>
    public static Version? ParseRelease(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Version.TryParse(text.StartsWith('v') ? text[1..] : text, out var version) && (version.Revision < 0) ? new Version(version.Major, version.Minor) : null;
    }

    private static Version? ReadRelease(string text) => text.Length == 0 ? null : ParseRelease(text) ?? throw new FormatException("A release of Kubernetes is no version.");
}
