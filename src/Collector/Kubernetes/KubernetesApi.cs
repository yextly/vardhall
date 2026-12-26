using Yextly.Vardhall.Collector.CycloneDx;

namespace Yextly.Vardhall.Collector.Kubernetes;

/// <summary>A kind of object in one version, such as policy/v1 PodDisruptionBudget. The version is a name, and is never compared as a number.</summary>
/// <param name="Group">Empty for the oldest kinds, such as ConfigMap.</param>
/// <param name="Version">Such as v1beta1.</param>
/// <param name="Kind">Such as Deployment.</param>
internal sealed record KubernetesApi(string Group, string Version, string Kind)
{
    /// <summary>Marks a component that is an API and not a package, so nobody looks for vulnerabilities in it.</summary>
    public const string KindProperty = "vardhall:kind";

    public const string PlatformProperty = "vardhall:api:platform";

    public Component ToComponent()
    {
        // Kubernetes itself calls the group without a name "core"
        var purl = $"pkg:generic/kubernetes-api/{(Group.Length == 0 ? "core" : Group)}/{Kind}@{Version}";
        return new Component
        {
            Type = "application",
            BomRef = purl,
            Group = Group.Length == 0 ? null : Group,
            Name = Kind,
            Version = Version,
            Purl = purl,
            Properties =
            [
                new Property { Name = KindProperty, Value = "api" },
                new Property { Name = PlatformProperty, Value = "kubernetes" },
            ],
        };
    }

    public override string ToString() => $"{(Group.Length == 0 ? "" : $"{Group}/")}{Version} {Kind}";
}
