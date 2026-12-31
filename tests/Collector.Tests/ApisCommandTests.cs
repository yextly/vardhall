using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Kubernetes;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class ApisCommandTests : IDisposable
{
    private const string Rendered = """
        ---
        # Source: shop/templates/service.yaml
        apiVersion: v1
        kind: Service
        metadata:
          name: shop
        ---
        # Source: shop/templates/nothing.yaml
        ---
        # Source: shop/templates/deployment.yaml
        kind: "Deployment"
        apiVersion: 'apps/v1'
        spec:
          template:
            # The version inside an object is not one of its own
            apiVersion: extensions/v1beta1
            kind: Deployment
            text: |
              apiVersion: batch/v1beta1
              kind: CronJob
        ---
        {"apiVersion": "policy/v1beta1", "kind": "PodDisruptionBudget"}
        ---
        apiVersion: apps/v1
        kind: Deployment
        """;

    private readonly TemporaryFolder _folder = new();
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    private FileInfo Sbom => new(Path.Combine(_folder.Directory.FullName, "chart.cdx.json"));

    public void Dispose()
    {
        _output.Dispose();
        _error.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public void EachApiIsThereOnce()
    {
        Assert.Equal(["v1 Service", "apps/v1 Deployment", "policy/v1beta1 PodDisruptionBudget"], Read(Rendered));
    }

    [Theory]
    [InlineData("{apiVersion: v1, kind: List, items: [{apiVersion: v1, kind: Secret}, {apiVersion: v1, kind: List, items: [{apiVersion: batch/v1, kind: Job}]}]}", "v1 Secret|batch/v1 Job")]
    [InlineData("{items: [{kind: Secret, apiVersion: v1}], kind: List, apiVersion: v1}", "v1 Secret")]
    // A field of another object with the same name
    [InlineData("{apiVersion: shop.example.com/v1alpha1, kind: Basket, items: [{name: a}, b]}", "shop.example.com/v1alpha1 Basket")]
    public void AListIsWhatItContains(string manifest, string expected)
    {
        Assert.Equal(expected.Split('|'), Read(manifest));
    }

    [Theory]
    [InlineData("")]
    [InlineData("---\n---\n")]
    [InlineData("text")]
    [InlineData("- apiVersion: v1\n  kind: Secret")]
    [InlineData("kind: Secret")]
    [InlineData("apiVersion: v1")]
    [InlineData("apiVersion: v1\nkind: [Secret]")]
    [InlineData("apiVersion: a/b/v1\nkind: Secret")]
    [InlineData("apiVersion: v1\nkind: Se/cret")]
    [InlineData("{apiVersion: v1, kind: List, items: [{kind: Secret}]}")]
    [InlineData("{apiVersion: v1, kind: List, items: [text]}")]
    [InlineData("apiVersion: v1\nkind: {{ .Values.kind }}")]
    [InlineData("apiVersion: v1\nkind: Secret\n  data: a")]
    [InlineData("--- !<%1b>")]
    [InlineData("%T \n: [[\"\"t\n?")]
    public void WhatIsNotARenderedChartFails(string manifest)
    {
        Assert.Throws<CollectionException>(() => Read(manifest));
    }

    [Fact]
    public void VeryDeepContentIsNoProblem()
    {
        var deep = string.Concat(Enumerable.Repeat("{apiVersion: v1, kind: List, items: [", 5000)) + string.Concat(Enumerable.Repeat("]}", 5000));

        Assert.Throws<CollectionException>(() => Read(deep));
    }

    [Fact]
    public void TheSbomIsValidAndMarksTheApis()
    {
        Assert.Equal(ApisCommand.Done, Run(Rendered));

        var content = File.ReadAllText(Sbom.FullName);
        var result = CycloneDX.Json.Validator.Validate(content, CycloneDX.SpecificationVersion.v1_6);
        Assert.True(result.Valid, string.Join('\n', result.Messages ?? []));

        var bom = JsonNode.Parse(content)!;
        Assert.Equal("shop", bom["metadata"]!["component"]!["name"]!.GetValue<string>());
        var budget = bom["components"]![2]!;
        Assert.Equal("policy", budget["group"]!.GetValue<string>());
        Assert.Equal("v1beta1", budget["version"]!.GetValue<string>());
        Assert.Equal("pkg:generic/kubernetes-api/policy/PodDisruptionBudget@v1beta1", budget["purl"]!.GetValue<string>());
        Assert.Contains(budget["properties"]!.AsArray(), x => (x!["name"]!.GetValue<string>() == "vardhall:kind") && (x["value"]!.GetValue<string>() == "api"));
        Assert.Null(bom["components"]![0]!["group"]);
        Assert.Contains("3 APIs", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AFailureLeavesNoOldFile()
    {
        File.WriteAllText(Sbom.FullName, "old");

        Assert.Equal(ApisCommand.Failed, Run("kind: Secret"));

        Assert.False(File.Exists(Sbom.FullName));
        Assert.Contains("line 1", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AMissingFileAndAnEmptyNameFail()
    {
        Assert.Equal(ApisCommand.Failed, ApisCommand.Run(new FileInfo(Path.Combine(_folder.Directory.FullName, "missing.yaml")), "shop", "1.4.0", Sbom, _output, _error));
        Assert.Equal(ApisCommand.Failed, Run(Rendered, " "));
    }

    private int Run(string manifest, string name = "shop")
    {
        var file = new FileInfo(Path.Combine(_folder.Directory.FullName, "rendered.yaml"));
        File.WriteAllText(file.FullName, manifest);
        return ApisCommand.Run(file, name, "1.4.0", Sbom, _output, _error);
    }

    private static IReadOnlyList<string> Read(string manifest)
    {
        using var reader = new StringReader(manifest);
        return [.. ManifestReader.Read(reader).Select(x => x.ToString())];
    }
}
