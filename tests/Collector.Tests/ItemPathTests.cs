using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class ItemPathTests
{
    [Theory]
    [InlineData(nameof(ItemKind.Environment), "contoso/test", null, "environments/contoso/test")]
    [InlineData(nameof(ItemKind.Cluster), "cluster-1", null, "clusters/cluster-1")]
    [InlineData(nameof(ItemKind.Vm), "web-01", null, "vms/web-01")]
    [InlineData(nameof(ItemKind.Bundle), "contoso-suite", "7.1", "bundles/contoso-suite/7.1")]
    [InlineData(nameof(ItemKind.Container), "localhost:5000/web/shop", "1.4.0", "containers/localhost:5000/web/shop/1.4.0")]
    [InlineData(nameof(ItemKind.Application), "shop", "feature/x", "applications/shop/feature%2Fx")]
    [InlineData(nameof(ItemKind.Application), "100%", "1%2F", "applications/100%25/1%252F")]
    [InlineData(nameof(ItemKind.Application), "/a//b/", "/", "applications/%2Fa%2F%2Fb%2F/%2F")]
    [InlineData(nameof(ItemKind.Application), "/", "1", "applications/%2F/1")]
    [InlineData(nameof(ItemKind.Environment), "a/", null, "environments/a%2F")]
    [InlineData(nameof(ItemKind.Application), "Größe 店", "ü", "applications/Größe 店/ü")]
    [InlineData(nameof(ItemKind.Application), "a\u001b[31mred", "1\n\u0085", "applications/a%1B[31mred/1%0A%85")]
    [InlineData(nameof(ItemKind.Application), "..", ".", "applications/../.")]
    public void AnItemHasOnePathThatLeadsBackToIt(string kind, string name, string? version, string expected)
    {
        var path = ItemPath.Create(Enum.Parse<ItemKind>(kind), name, version);

        Assert.Equal(expected, path.ToString());
        Assert.Equal(path, ItemPath.Parse(expected));
        Assert.Equal((kind, name, version, false), (path.Kind.ToString(), path.Name, path.Version, path.IsFolder));
    }

    [Fact]
    public void EveryNameLeadsBackToItself()
    {
        const string Characters = "//%%25F2f:aB ü.\u001b\u0085";
        // Always the same ones, so a failure can be repeated
#pragma warning disable CA5394
        var random = new Random(1);
        string Create() => new([.. Enumerable.Range(0, random.Next(1, 8)).Select(_ => Characters[random.Next(Characters.Length)])]);
#pragma warning restore CA5394
        var seen = new Dictionary<string, (ItemKind, string, string?)>(StringComparer.Ordinal);

        for (var i = 0; i < 20_000; i++)
        {
            var kind = Enum.GetValues<ItemKind>()[i % 6];
            var (name, version) = (Create(), ItemPath.HasVersions(kind) ? Create() : null);
            var text = ItemPath.Create(kind, name, version).ToString();
            var path = ItemPath.Parse(text);

            Assert.Equal((kind, name, version, false), (path.Kind, path.Name, path.Version, path.IsFolder));
            Assert.Equal(text, path.ToString());
            // Two items never have the same path
            Assert.True(seen.TryAdd(text, (kind, name, version)) || (seen[text] == (kind, name, version)), text);
        }
    }

    [Theory]
    [InlineData("bundles/", nameof(ItemKind.Bundle), "")]
    [InlineData("bundles/contoso-suite/", nameof(ItemKind.Bundle), "contoso-suite")]
    [InlineData("environments/contoso/", nameof(ItemKind.Environment), "contoso")]
    [InlineData("containers/registry.example.com/web/", nameof(ItemKind.Container), "registry.example.com/web")]
    [InlineData("applications/a%25b/", nameof(ItemKind.Application), "a%b")]
    public void ASlashAtTheEndMakesAFolder(string text, string kind, string name)
    {
        var path = ItemPath.Parse(text);

        Assert.Equal((kind, name, null, true), (path.Kind.ToString(), path.Name, path.Version, path.IsFolder));
        Assert.Equal(text, path.ToString());
    }

    [Theory]
    [InlineData("", "1 to 2000 characters")]
    [InlineData("/bundles/a/1", "does not start with")]
    [InlineData("bundle/a/1", "and not with \"bundle\"")]
    [InlineData("C:/Program Files/Git/bundles/a/1", "and not with \"C:\"")]
    [InlineData("bundles", "Write bundles/ for all of them")]
    [InlineData("bundles/a", "Write bundles/a/ for all its versions")]
    [InlineData("bundles/a//1", "has \"//\"")]
    [InlineData("bundles//", "has \"//\"")]
    [InlineData("environments/a//", "has \"//\"")]
    [InlineData("bundles/a%20b/1", "Write %25")]
    [InlineData("bundles/a/1%", "Write %25")]
    [InlineData("bundles/a/1%+1", "Write %25")]
    [InlineData("bundles/a/1%41", "Write %25")]
    [InlineData("bundles/a\n/1", "control characters")]
    public void AWrongPathIsRefusedWithACorrectOne(string text, string expected)
    {
        var problem = Assert.Throws<CollectionException>(() => ItemPath.Parse(text)).Message;

        Assert.Contains(expected, problem, StringComparison.Ordinal);
        Assert.True((expected == "Write %25") || problem.Contains("bundles/contoso-suite/7.1", StringComparison.Ordinal) || problem.Contains("environments/contoso/test", StringComparison.Ordinal), problem);
    }

    [Fact]
    public void AnEntryWithoutAVersionIsInTheFolderWithItsName() => Assert.Equal("applications/shop/", ItemPath.Create(ItemKind.Application, "shop").ToString());
}
