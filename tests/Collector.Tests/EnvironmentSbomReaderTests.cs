using System.Text;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class EnvironmentSbomReaderTests
{
    [Fact]
    public void AnEnvironmentIsRead()
    {
        var bom = EnvironmentFile.Create("cluster-a/quillfern/test", "cluster-a", (EnvironmentFile.Shop, "1.4.0"));

        var environment = EnvironmentSbomReader.Read(bom.ToBytes());

        Assert.Equal("cluster-a/quillfern/test", environment.Name);
        Assert.Equal("cluster-a", environment.Cluster);
        Assert.Equal(EnvironmentFile.Now, environment.Timestamp);
        Assert.True(environment.IsComplete);
        Assert.Equal([$"{EnvironmentFile.Shop}:1.4.0"], environment.Containers.Select(x => x.ToString()));
    }

    [Fact]
    public void AClusterBelongsToNoOtherCluster()
    {
        Assert.Null(EnvironmentSbomReader.Read(EnvironmentFile.Create("cluster-a", null).ToBytes()).Cluster);
    }

    [Fact]
    public void SpacesAroundANameAreIgnored()
    {
        Assert.Equal("cluster-a", EnvironmentSbomReader.Read(EnvironmentFile.Create(" cluster-a ", null).ToBytes()).Name);
    }

    [Fact]
    public void TheTestFilesAreValidCycloneDx()
    {
        var bom = EnvironmentFile.Create("cluster-a/quillfern/test", "cluster-a", (EnvironmentFile.Shop, "1.4.0"));

        var result = CycloneDX.Json.Validator.Validate(bom.ToJsonString(), CycloneDX.SpecificationVersion.v1_6);
        Assert.True(result.Valid, string.Join('\n', result.Messages ?? []));
    }

    [Fact]
    public void AFileIsCompleteOnlyWhenItSaysSo()
    {
        var silent = EnvironmentFile.Create("cluster-a", null);
        silent.Remove("compositions");
        var incomplete = EnvironmentFile.Create("cluster-a", null);
        incomplete["compositions"]![0]!["aggregate"] = "incomplete";
        var gap = EnvironmentFile.Create("cluster-a", null);
        gap["metadata"]!["properties"]!.AsArray().Add((JsonNode)EnvironmentFile.Property("vardhall:gap", "reports 1.0: the chart could not be read"));

        Assert.All([silent, incomplete, gap], x => Assert.False(EnvironmentSbomReader.Read(x.ToBytes()).IsComplete));
    }

    [Fact]
    public void AnythingButAContainerIsIgnored()
    {
        var bom = EnvironmentFile.Create("cluster-a", null, (EnvironmentFile.Shop, "1.4.0"));
        bom["components"]![0]!["type"] = "library";

        Assert.Empty(EnvironmentSbomReader.Read(bom.ToBytes()).Containers);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("""{ "bomFormat": "SPDX" }""")]
    [InlineData("""{ "bomFormat": 1 }""")]
    [InlineData("""{ "bomFormat": "CycloneDX", "bomFormat": "CycloneDX" }""")]
    [InlineData("""{ "bomFormat": "CycloneDX" }""")]
    public void AnotherFileIsRejected(string content)
    {
        Assert.Throws<CollectionException>(() => EnvironmentSbomReader.Read(Encoding.UTF8.GetBytes(content)));
    }

    [Theory]
    [InlineData("name")]
    [InlineData("timestamp")]
    [InlineData("kind")]
    [InlineData("components")]
    [InlineData("container name")]
    [InlineData("container version")]
    public void AMissingRequiredFieldIsRejected(string field)
    {
        var bom = EnvironmentFile.Create("cluster-a/quillfern/test", "cluster-a", (EnvironmentFile.Shop, "1.4.0"));
        _ = field switch
        {
            "name" => bom["metadata"]!["component"]!.AsObject().Remove("name"),
            "timestamp" => bom["metadata"]!.AsObject().Remove("timestamp"),
            "kind" => bom["metadata"]!.AsObject().Remove("properties"),
            "components" => bom.Remove("components"),
            "container name" => bom["components"]![0]!.AsObject().Remove("name"),
            _ => bom["components"]![0]!.AsObject().Remove("version"),
        };

        Assert.Throws<CollectionException>(() => EnvironmentSbomReader.Read(bom.ToBytes()));
    }
}
