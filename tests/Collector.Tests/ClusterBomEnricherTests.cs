using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Clusters;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class ClusterBomEnricherTests
{
    private const string Kubernetes = "pkg:github/kubernetes/kubernetes@v1.34.2";
    private const string Containerd = "pkg:github/containerd/containerd@v1.7.25";

    [Theory]
    [InlineData("pkg:k8s/k8s.io%2Fkubernetes@v1.34.2", Kubernetes)]
    [InlineData("pkg:k8s/k8s.io%2Fkubelet@1.34.2", Kubernetes)]
    [InlineData("pkg:k8s/k8s.io/kube-proxy@1.34.2", Kubernetes)]
    [InlineData("pkg:k8s/upstream/k8s.io%2Fapiserver@1.34.2", Kubernetes)]
    [InlineData("pkg:k8s/k8s.io%2Fkubelet@1.34.2%2Brke2r1", Kubernetes)]
    [InlineData("pkg:k8s/aks/k8s.io%2Fkubelet@1.34.2-hotfix.20260110", Kubernetes)]
    [InlineData("pkg:k8s/k8s.io%2Fkubelet@1.34.2-rc.1", null)]
    [InlineData("pkg:k8s/k8s.io%2Fkubelet@1.34", null)]
    [InlineData("pkg:k8s/eks/k8s.io%2Fkubelet@1.34.2-eks-8ccc7ba", null)]
    [InlineData("pkg:k8s/gke/k8s.io%2Fkubelet@1.34.2-gke.2300", null)]
    [InlineData("pkg:k8s/ocp/k8s.io%2Fkubelet@1.34.2%2Bc7ee51f", null)]
    // These have versions of their own, which would be taken for one of Kubernetes
    [InlineData("pkg:k8s/k8s.io%2Fingress-nginx@1.34.2", null)]
    [InlineData("pkg:k8s/k8s.io%2Fcloud-provider@1.34.2", null)]
    [InlineData("pkg:k8s/go.etcd.io%2Fetcd%2Fv3@3.5.21", null)]
    [InlineData("pkg:golang/github.com%2Fcontainerd%2Fcontainerd@v1.7.25", Containerd)]
    [InlineData("pkg:golang/github.com/containerd/containerd@1.7.25-1", Containerd)]
    [InlineData("pkg:golang/github.com/containerd/containerd@2.0.0-rc.1", null)]
    [InlineData("pkg:golang/github.com/cri-o/cri-o@1.34.2", null)]
    public void OnlyWhatIsPublishedUnderAnotherNameIsTranslated(string purl, string? expected)
    {
        Assert.Equal(expected, PublishedClusterPart.Find(purl)?.Purl);
    }

    [Fact]
    public void ThePublishedNamesAreAddedOnceForEachVersion()
    {
        var bom = CreateCluster(
            "v1.34.2", "pkg:k8s/k8s.io%2Fapiserver@v1.34.2", "pkg:k8s/k8s.io%2Fkubelet@v1.34.2", "pkg:k8s/k8s.io%2Fkubelet@v1.33.6", "pkg:golang/github.com%2Fcontainerd%2Fcontainerd@v1.7.25", "pkg:k8s/go.etcd.io%2Fetcd%2Fv3@3.5.21");
        var before = bom["components"]!.AsArray().Select(x => x!.ToJsonString()).ToList();

        var result = ClusterBomEnricher.AddPublishedNames(bom)!;

        Assert.Equal([Kubernetes, "pkg:github/kubernetes/kubernetes@v1.33.6", Containerd], result.Added);
        Assert.Equal(["pkg:k8s/go.etcd.io%2Fetcd%2Fv3@3.5.21"], result.NotTranslated);
        var components = bom["components"]!.AsArray();
        // The last one is etcd, which has no published name
        Assert.Equal(before.SkipLast(1), components.Take(before.Count - 1).Select(x => x!.ToJsonString()));
        Assert.Equal("""[{"name":"vardhall:identified","value":"false"}]""", components[before.Count - 1]!["properties"]!.ToJsonString());
        var added = components[before.Count]!;
        Assert.Equal("cpe:2.3:a:kubernetes:kubernetes:1.34.2:*:*:*:*:*:*:*", added["cpe"]!.GetValue<string>());
        Assert.Equal("1.34.2", added["version"]!.GetValue<string>());
        Assert.Equal("pkg:k8s/k8s.io%2Fkubernetes@v1.34.2", added["properties"]![0]!["value"]!.GetValue<string>());
        Assert.Equal("cpe:2.3:a:linuxfoundation:containerd:1.7.25:*:*:*:*:*:*:*", components[^1]!["cpe"]!.GetValue<string>());
    }

    [Fact]
    public void TheClusterItselfIsEnough()
    {
        Assert.Equal([Kubernetes], ClusterBomEnricher.AddPublishedNames(CreateCluster("v1.34.2"))!.Added);
    }

    [Fact]
    public void ASecondRunAddsNothing()
    {
        var bom = CreateCluster("v1.34.2", "pkg:golang/github.com%2Fcontainerd%2Fcontainerd@v1.7.25", "pkg:k8s/kube-dns");
        ClusterBomEnricher.AddPublishedNames(bom);
        var before = bom.ToJsonString();

        Assert.Empty(ClusterBomEnricher.AddPublishedNames(bom)!.Added);
        Assert.Equal(before, bom.ToJsonString());
    }

    [Fact]
    public void AClusterWhosePartsAreNotMarkedIsRefused()
    {
        var bom = CreateCluster("v1.34.2", "pkg:k8s/kube-dns");
        ClusterBomEnricher.AddPublishedNames(bom);
        ClusterBomEnricher.CheckNames(bom);

        bom["components"]!.AsArray().Single(x => x!["purl"]?.GetValue<string>() == "pkg:k8s/kube-dns")!.AsObject().Remove("properties");

        Assert.Throws<CollectionException>(() => ClusterBomEnricher.CheckNames(bom));
    }

    /// <summary>.NET reads half of a character without a word, and cannot compare it.</summary>
    [Fact]
    public void AClusterWithADamagedTextIsRefused()
    {
        var bom = CreateCluster("v1.34.2");
        ClusterBomEnricher.AddPublishedNames(bom);
        bom["components"]![0]!["description"] = JsonNode.Parse("""
            "\ud800"
            """);

        var failure = Assert.Throws<CollectionException>(() => ClusterBomEnricher.CheckNames(bom));

        Assert.Contains("not valid CycloneDX", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WhatTrivyDescribesWithoutItsContentIsNotShownAsChecked()
    {
        var bom = CreateCluster("v1.34.2", "pkg:golang/github.com%2Fcri-o%2Fcri-o@v1.34.2", "pkg:oci/etcd@sha256:00?repository_url=registry.example.com%2Fetcd", "pkg:golang/github.com%2Fcontainerd%2Fcontainerd@v1.7.25");
        var components = bom["components"]!.AsArray();
        components.Add((JsonNode)new JsonObject { ["type"] = "operating-system", ["bom-ref"] = "os", ["name"] = "ubuntu", ["version"] = "24.04.2" });
        // The group of the parts of a node, and a kubelet whose version has no package URL
        components.Add((JsonNode)new JsonObject { ["type"] = "application", ["bom-ref"] = "group", ["name"] = "node-core-components" });
        components.Add((JsonNode)new JsonObject { ["type"] = "application", ["bom-ref"] = "kubelet", ["name"] = "k8s.io/kubelet", ["version"] = "v1.34.2-hotfix.1" });

        var result = ClusterBomEnricher.AddPublishedNames(bom)!;

        string[] expected = ["k8s.io/kubelet v1.34.2-hotfix.1", "pkg:golang/github.com%2Fcri-o%2Fcri-o@v1.34.2", "pkg:oci/etcd@sha256:00?repository_url=registry.example.com%2Fetcd", "ubuntu 24.04.2"];
        Assert.Equal(expected, result.NotTranslated);
        Assert.Equal(["component-0", "component-1", "kubelet", "os"], components.Where(x => x!["properties"]?.ToJsonString().Contains("vardhall:identified", StringComparison.Ordinal) == true).Select(x => x!["bom-ref"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        ClusterBomEnricher.CheckNames(bom);
    }

    [Fact]
    public void ContainerdInAContainerIsOnlyALibrary()
    {
        var bom = CreateCluster("v1.34.2", "pkg:golang/github.com/containerd/containerd@v1.7.25");
        bom["metadata"]!["component"]!["purl"] = "pkg:oci/shop@sha256:00";
        var before = bom.ToJsonString();

        Assert.Null(ClusterBomEnricher.AddPublishedNames(bom));
        Assert.Equal(before, bom.ToJsonString());
    }

    [Fact]
    public void AClusterWhoseVersionSaysNothingFails()
    {
        var bom = CreateCluster("v1.34.2", "pkg:k8s/eks/k8s.io%2Fkubelet@1.34.2-eks-8ccc7ba", "pkg:golang/github.com%2Fcontainerd%2Fcontainerd@v1.7.25");
        bom["metadata"]!["component"]!["purl"] = "pkg:k8s/eks/k8s.io%2Fkubernetes@1.34.2-eks-8ccc7ba";

        var failure = Assert.Throws<CollectionException>(() => ClusterBomEnricher.AddPublishedNames(bom));

        Assert.Contains("eks", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheResultIsValidCycloneDx()
    {
        var bom = CreateCluster("v1.34.2", "pkg:k8s/k8s.io%2Fkubelet@v1.33.6", "pkg:golang/github.com%2Fcontainerd%2Fcontainerd@v1.7.25");

        ClusterBomEnricher.AddPublishedNames(bom);

        var result = CycloneDX.Json.Validator.Validate(bom.ToJsonString(), CycloneDX.SpecificationVersion.v1_6);
        Assert.True(result.Valid, string.Join('\n', result.Messages ?? []));
    }

    [Theory]
    [InlineData("""{"bomFormat":"CycloneDX"}""")]
    [InlineData("""{"bomFormat":"CycloneDX","components":[{"purl":7}]}""")]
    public void ABrokenFileFails(string content)
    {
        Assert.Throws<CollectionException>(() => ClusterBomEnricher.AddPublishedNames(JsonNode.Parse(content)!.AsObject()));
    }

    // In the form that Trivy writes: the cluster is the subject, and each node is a component without a package URL
    private static JsonObject CreateCluster(string version, params string[] purls)
    {
        var cluster = $"pkg:k8s/k8s.io%2Fkubernetes@{version}";
        return new JsonObject
        {
            ["bomFormat"] = "CycloneDX",
            ["specVersion"] = "1.6",
            ["version"] = 1,
            ["metadata"] = new JsonObject
            {
                ["component"] = new JsonObject { ["type"] = "platform", ["bom-ref"] = cluster, ["name"] = "k8s.io/kubernetes", ["version"] = version, ["purl"] = cluster },
            },
            ["components"] = new JsonArray([
                new JsonObject { ["type"] = "platform", ["bom-ref"] = "node-1", ["name"] = "node-1" },
                .. purls.Select((x, i) => (JsonNode)new JsonObject { ["type"] = "application", ["bom-ref"] = $"component-{i}", ["name"] = "component", ["purl"] = x }),
            ]),
        };
    }
}
