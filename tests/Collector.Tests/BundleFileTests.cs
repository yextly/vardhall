using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Uploads;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class BundleFileTests
{
    [Fact]
    public void ABundleIsAcceptedAndContainersWithoutApplicationsAreNamed()
    {
        var upload = Create(Bundle());

        Assert.Equal(("Suite", "7.0", "platform", 3), (upload.Name, upload.Version, upload.Type, upload.ComponentCount));
        Assert.Equal([$"{EnvironmentFile.Ingress}:3.0"], upload.ContainersWithoutApplications);
    }

    [Fact]
    public void OtherComponentsAreIgnored()
    {
        var bom = Bundle();
        bom["components"]!.AsArray().Add((JsonNode)new JsonObject { ["type"] = "file", ["name"] = "chart" });

        Assert.Equal(4, Create(bom).ComponentCount);
    }

    [Fact]
    public void AnApplicationWithoutAUsableNameKeepsItsLinks()
    {
        var bom = Bundle();
        bom["components"]![2]!["purl"] = "pkg:nuget/Contoso%20Cart@1.0";

        var upload = SbomUpload.Create(bom.ToBytes(), "Suite", "7.0", isLatest: true, line: null, addsNames: true);

        Assert.Single(upload.Enrichment!.Unidentified);
        Assert.Equal([$"{EnvironmentFile.Ingress}:3.0"], upload.ContainersWithoutApplications);
        Assert.Null(JsonNode.Parse(upload.Content.Span)!["components"]![2]!["purl"]);
    }

    [Fact]
    public void APlatformWithoutTheMarkIsNoBundle()
    {
        AssertRejected("describes an environment", x => x["metadata"]!.AsObject().Remove("properties"));
        AssertRejected("describes an environment", x => x["metadata"]!["properties"]![0]!["value"] = "false");
    }

    [Fact]
    public void AClusterIsNoBundleAndNeedsThePublishedNames()
    {
        const string Kubernetes = "pkg:k8s/k8s.io%2Fkubernetes@v1.33.4";
        var bom = new JsonObject
        {
            ["bomFormat"] = "CycloneDX",
            ["specVersion"] = "1.6",
            ["metadata"] = new JsonObject { ["component"] = new JsonObject { ["type"] = "platform", ["bom-ref"] = Kubernetes, ["name"] = "k8s.io/kubernetes", ["version"] = "v1.33.4", ["purl"] = Kubernetes } },
            ["components"] = new JsonArray(new JsonObject { ["type"] = "platform", ["bom-ref"] = "node-1", ["name"] = "node-1" }),
        };

        Assert.Contains("vardhall enrich", Assert.Throws<CollectionException>(() => CreateCluster(bom)).Message, StringComparison.Ordinal);

        Clusters.ClusterBomEnricher.AddPublishedNames(bom);
        var upload = CreateCluster(bom);

        Assert.Equal(("cluster-a", "1.33.4", "cluster", 2), (upload.Name, upload.Version, upload.Type, upload.ComponentCount));
        Assert.Empty(upload.ContainersWithoutApplications);

        static SbomUpload CreateCluster(JsonObject bom) => SbomUpload.Create(System.Text.Encoding.UTF8.GetBytes(bom.ToJsonString()), "cluster-a", "1.33.4", isLatest: true, line: null);
    }

    [Fact]
    public void WhatTheHubWouldLoseIsRejected()
    {
        AssertRejected("components of its own", x => x["components"]![0]!["components"] = new JsonArray(new JsonObject { ["type"] = "application", ["name"] = "cart", ["version"] = "1.0" }));
        AssertRejected("No container of the bundle depends on cart:1.0", x => x.Remove("dependencies"));
        AssertRejected("which is no application", x => x["dependencies"]![1]!["dependsOn"] = new JsonArray("missing"));
        AssertRejected("which is no application", x => x["dependencies"]![1]!["dependsOn"] = new JsonArray("ingress"));
        AssertRejected("no container", x => x["components"]!.AsArray().RemoveRange(0, 2));
        AssertRejected("cart has no version", x => x["components"]![2]!.AsObject().Remove("version"));
        AssertRejected("no \"bom-ref\"", x => x["components"]![2]!.AsObject().Remove("bom-ref"));
        AssertRejected("Two components", x => x["components"]![2]!["bom-ref"] = "shop");
    }

    [Theory]
    [InlineData("shop", "2.0")]
    [InlineData("registry.example.com/web/shop:2.0", "2.0")]
    [InlineData("registry.example.com/web/shop@sha256:00", "2.0")]
    [InlineData(" registry.example.com/web/shop", "2.0")]
    [InlineData("registry.example.com/web/shop", "2.0 ")]
    public void AContainerThatNoEnvironmentCanMatchIsRejected(string name, string version)
    {
        AssertRejected("of a container has to be its", x =>
        {
            x["components"]![0]!["name"] = name;
            x["components"]![0]!["version"] = version;
        });
    }

    [Fact]
    public void TheRepositoryOfAContainerCanHaveUpperCase()
    {
        var bom = Bundle();
        bom["components"]![0]!["name"] = "Registry.example.com/Web/Shop";

        Assert.Equal(3, Create(bom).ComponentCount);
    }

    [Theory]
    [InlineData("name", "cart ")]
    [InlineData("version", " 1.0")]
    public void AnApplicationWithSpacesAroundIsRejected(string field, string value)
    {
        AssertRejected("start or end with a space", x => x["components"]![2]![field] = value);
    }

    [Theory]
    [InlineData("name", "ca\u001brt")]
    [InlineData("name", "cart\n")]
    [InlineData("version", "1\u0085.0")]
    public void AnApplicationWithControlCharactersIsRejected(string field, string value)
    {
        AssertRejected("cannot have control characters", x => x["components"]![2]![field] = value);
    }

    /// <summary>A terminal would obey them.</summary>
    [Theory]
    [InlineData("of a container has to be its repository", """{ "type": "container", "bom-ref": "x", "name": "regis\u001btry.example.com/web/x", "version": "1" }""")]
    [InlineData("of a container has to be its tag", """{ "type": "container", "bom-ref": "x", "name": "registry.example.com/web/x", "version": "1\u001b" }""")]
    [InlineData("has no version", """{ "type": "application", "bom-ref": "x", "name": "x\u001b" }""")]
    [InlineData("components of its own", """{ "type": "file", "name": "x\u001b", "components": [{}] }""")]
    [InlineData("Two components", """{ "type": "application", "bom-ref": "cart\u001b", "name": "x", "version": "1" }""")]
    [InlineData("not valid CycloneDX", """{ "type": "application", "x\u001b": 1, "x\u001b": 2 }""")]
    public void NoMessageHasControlCharactersOfTheFile(string reason, string component)
    {
        var bom = Bundle();
        bom["components"]![2]!["bom-ref"] = "cart\u001b";
        bom["components"]!.AsArray().Add(JsonNode.Parse(component));

        AssertHasNoControlCharacters(reason, bom);
    }

    [Fact]
    public void NoMessageAboutWhatIsInsideHasControlCharactersOfTheFile()
    {
        var bom = Bundle();
        bom["dependencies"]![1]!["dependsOn"] = new JsonArray("missing\u001b");

        AssertHasNoControlCharacters("which is no application", bom);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void TheSameComponentTwiceIsRejected(int index)
    {
        AssertRejected("twice", x =>
        {
            var copy = x["components"]![index]!.DeepClone();
            copy["bom-ref"] = "copy";
            x["components"]!.AsArray().Add(copy);
        });
    }

    [Theory]
    [InlineData("components", "[5]")]
    [InlineData("components", """[{ "type": 5 }]""")]
    [InlineData("dependencies", """[{ "ref": "shop", "dependsOn": [5] }]""")]
    [InlineData("dependencies", "[null, 5]")]
    public void AnUnexpectedContentIsAnErrorAndNotACrash(string name, string value)
    {
        AssertRejected("", x => x[name] = JsonNode.Parse(value));
    }

    private static void AssertRejected(string reason, Action<JsonObject> change)
    {
        var bom = Bundle();
        change(bom);

        Assert.Contains(reason, Assert.Throws<CollectionException>(() => Create(bom)).Message, StringComparison.Ordinal);
    }

    private static void AssertHasNoControlCharacters(string reason, JsonObject bom)
    {
        var message = Assert.Throws<CollectionException>(() => Create(bom)).Message;
        Assert.Contains(reason, message, StringComparison.Ordinal);
        Assert.DoesNotContain(message, char.IsControl);
    }

    private static SbomUpload Create(JsonObject bom) => SbomUpload.Create(bom.ToBytes(), "Suite", "7.0", isLatest: true, line: null);

    private static JsonObject Bundle() => new()
    {
        ["bomFormat"] = "CycloneDX",
        ["specVersion"] = "1.6",
        ["version"] = 1,
        ["metadata"] = new JsonObject
        {
            ["component"] = new JsonObject { ["type"] = "platform", ["bom-ref"] = "bundle", ["name"] = "suite", ["version"] = "7.0" },
            ["properties"] = new JsonArray(EnvironmentFile.Property("vardhall:bundle", "true")),
        },
        ["components"] = new JsonArray(
            Component("container", "shop", EnvironmentFile.Shop, "2.0"),
            Component("container", "ingress", EnvironmentFile.Ingress, "3.0"),
            Component("application", "cart", "cart", "1.0")),
        ["dependencies"] = new JsonArray(
            new JsonObject { ["ref"] = "bundle", ["dependsOn"] = new JsonArray("shop", "ingress") },
            new JsonObject { ["ref"] = "shop", ["dependsOn"] = new JsonArray("cart") }),
    };

    private static JsonObject Component(string type, string reference, string name, string version) =>
        new() { ["type"] = type, ["bom-ref"] = reference, ["name"] = name, ["version"] = version };
}
