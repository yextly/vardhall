using System.Text;
using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Collector.Tests;

public sealed class RunningContainerReaderTests
{
    private const string Digest = "sha256:1a83f8503a70bf0197c8a1dbf96a12ade5954714e9170955cc6e9159431b7a71";

    [Theory]
    [InlineData("nginx", "docker.io/library/nginx:latest")]
    [InlineData("nginx:1.29", "docker.io/library/nginx:1.29")]
    [InlineData("grafana/grafana:12.0", "docker.io/grafana/grafana:12.0")]
    [InlineData("docker.io/traefik:v3.6", "docker.io/library/traefik:v3.6")]
    [InlineData("index.docker.io/library/traefik:v3.6", "docker.io/library/traefik:v3.6")]
    [InlineData("localhost/shop:1", "localhost/shop:1")]
    [InlineData("localhost:5000/shop", "localhost:5000/shop:latest")]
    [InlineData("registry:5000/web/shop:1.4.0", "registry:5000/web/shop:1.4.0")]
    [InlineData("Registry.example.com/web/shop:1.4.0-RC1", "registry.example.com/web/shop:1.4.0-RC1")]
    [InlineData($"registry.example.com/web/shop:1.4.0@{Digest}", "registry.example.com/web/shop:1.4.0")]
    // No tag, and nobody can read it from the digest
    [InlineData($"redis@{Digest}", null)]
    [InlineData(Digest, null)]
    [InlineData("1a83f8503a70", null)]
    // A registry for Docker, but no SBOM can have this name
    [InlineData("MyRegistry/shop:1", null)]
    [InlineData("registry.example.com/", null)]
    [InlineData(":1", null)]
    [InlineData("shop:", null)]
    public void AShortNameBecomesTheOneOfTheSbom(string image, string? expected) => Assert.Equal(expected, RunningContainerReader.FindName(image)?.ToString());

    [Fact]
    public void KubernetesSaysWhatRuns()
    {
        var list = Read("""
            { "kind": "List", "items": [
              { "kind": "Pod",
                "spec": {
                  "initContainers": [{ "image": "busybox:1.37" }],
                  "containers": [{ "image": "nginx:1.29", "env": [{ "name": "KEY", "value": "invented-secret" }] }, { "image": "team/shop:2" }],
                  "ephemeralContainers": [{ "image": "registry.example.com/tools/debug:1" }] },
                "status": { "phase": "Running" } },
              { "kind": "Pod", "spec": { "containers": [{ "image": "nginx:1.29" }] }, "status": { "phase": "Pending" } },
              { "kind": "Pod", "spec": { "containers": [{ "image": "ended:1" }] }, "status": { "phase": "Succeeded" } },
              { "kind": "Pod", "spec": { "containers": [{ "image": "failed:1" }] }, "status": { "phase": "Failed" } },
              { "kind": "CronJob", "spec": { "jobTemplate": { "spec": { "template": { "spec": { "containers": [{ "image": "night:1" }] } } } } } },
              { "kind": "CronJob", "spec": { "suspend": true, "jobTemplate": { "spec": { "template": { "spec": { "containers": [{ "image": "paused:1" }] } } } } } }
            ] }
            """);

        Assert.Equal(["docker.io/library/busybox:1.37", "docker.io/library/nginx:1.29", "docker.io/library/night:1", "docker.io/team/shop:2", "registry.example.com/tools/debug:1"], Show(list));
        Assert.Empty(list.Unnamed);
    }

    [Theory]
    [InlineData("team/shop:2", "quay.io/team/shop:2", "docker.io/team/shop:2", "quay.io/team/shop:2")]
    [InlineData("team/shop", "quay.io/team/shop:latest", "docker.io/team/shop:latest", "quay.io/team/shop:latest")]
    [InlineData("redis:8", "docker.io/library/redis:8", "docker.io/library/redis:8")]
    [InlineData($"team/shop:2@{Digest}", "quay.io/team/shop:2", "docker.io/team/shop:2", "quay.io/team/shop:2")]
    // Another name for the same image, or only its number
    [InlineData("team/shop:2", "quay.io/team/shop:3", "docker.io/team/shop:2")]
    [InlineData("team/shop:2", "quay.io/other/shop:2", "docker.io/team/shop:2")]
    [InlineData("team/shop:2", Digest, "docker.io/team/shop:2")]
    [InlineData("registry.example.com/team/shop:2", "quay.io/team/shop:2", "registry.example.com/team/shop:2")]
    public void TheNodeCanNameAnotherRegistryForAShortName(string image, string started, params string[] expected) =>
        Assert.Equal(expected, Show(Read($$"""{ "kind": "Pod", "spec": { "containers": [{ "name": "a", "image": "{{image}}" }] }, "status": { "phase": "Running", "containerStatuses": [{ "name": "a", "image": "{{started}}" }] } }""")));

    [Fact]
    public void AShortNameDoesNotTakeTheRegistryOfAnotherContainer()
    {
        var list = Read("""
            { "kind": "Pod",
              "spec": { "initContainers": [{ "name": "a", "image": "redis:8" }], "containers": [{ "name": "b", "image": "registry.example.com/mirror/redis:8" }, { "name": "c", "image": "redis:8" }] },
              "status": { "phase": "Running", "containerStatuses": [{ "name": "b", "image": "registry.example.com/mirror/redis:8" }, { "name": "a", "image": "registry.example.com/mirror/redis:8" }, { "name": "c", "image": "docker.io/library/redis:8" }] } }
            """);

        Assert.Equal(["docker.io/library/redis:8", "registry.example.com/mirror/redis:8"], Show(list));
    }

    [Fact]
    public void AnImageStartedByItsNumberHasNoName()
    {
        var list = Read($$"""[{ "Image": "{{Digest}}", "Config": { "Image": "1a83" } }]""");

        Assert.Equal([Digest], list.Unnamed);
        Assert.Empty(list.Containers);
    }

    /// <summary>Docker then shows "redis" for an image that runs by its digest, and "latest" would be a guess.</summary>
    [Fact]
    public void AShortenedListOfDockerIsRefused()
    {
        Assert.Contains("--no-trunc", Assert.Throws<CollectionException>(() => Read("""{ "ID": "7d12246f9ddc", "Image": "redis", "State": "running" }""")).Message, StringComparison.Ordinal);
        Assert.Equal([$"redis@{Digest}"], Read($$"""{ "ID": "7d12246f9ddc166b4152a55dfeb8a122062782579f8da8bb6e9c4b5de4bac642", "Image": "redis@{{Digest}}", "State": "running" }""").Unnamed);
    }

    [Theory]
    // "docker ps --no-trunc --format json" and the same with --all
    [InlineData("{\"Image\":\"nginx:1.29\",\"State\":\"running\"}\n{\"Image\":\"alpine:3.22\",\"State\":\"exited\"}\n{\"Image\":\"1a83f8503a70\",\"State\":\"running\"}\n")]
    // Podman writes a list
    [InlineData("""[{ "Image": "docker.io/library/nginx:1.29", "State": "running" }, { "Image": "1a83f8503a70" }]""")]
    // "docker inspect"
    [InlineData($$"""[{ "Image": "{{Digest}}", "Config": { "Image": "nginx:1.29" }, "State": { "Status": "running" } }, { "Image": "x", "Config": { "Image": "alpine:3.22" }, "State": { "Status": "exited" } }, { "Config": { "Image": "1a83f8503a70" }, "State": { "Status": "paused" } }]""")]
    public void DockerSaysWhatRuns(string json)
    {
        var list = Read(json);

        Assert.Equal(["docker.io/library/nginx:1.29"], Show(list));
        Assert.Equal(["1a83f8503a70"], list.Unnamed);
    }

    [Fact]
    public void AFileOfWindowsPowerShellCanBeRead() =>
        Assert.Equal(["docker.io/library/nginx:1.29"], Show(RunningContainerReader.Read([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("{\"Image\":\"nginx:1.29\"}\r\n")])));

    [Theory]
    [InlineData("", "Nothing in the list runs")]
    [InlineData("[]", "Nothing in the list runs")]
    [InlineData("""{ "kind": "List", "items": [] }""", "Nothing in the list runs")]
    [InlineData("""{ "kind": "List" }""", "Nothing in the list runs")]
    [InlineData("NAME  READY", "cannot be read")]
    [InlineData("""{ "Image": 5 }""", "cannot be read")]
    [InlineData("""{ "Image": "a", "Image": "b" }""", "cannot be read")]
    [InlineData("5", "cannot be used")]
    [InlineData("null", "cannot be used")]
    [InlineData("""{ "bomFormat": "CycloneDX" }""", "has no image")]
    [InlineData("""{ "kind": "Deployment" }""", "the kind \"Deployment\"")]
    [InlineData("""{ "kind": "Pod", "spec": { "containers": [{ "name": "x" }] } }""", "has no image")]
    [InlineData("""{ "kind": "Pod", "spec": { "containers": [5] } }""", "has no image")]
    [InlineData("""{ "kind": "Pod" }""", "has no container")]
    [InlineData("""{ "kind": "List", "items": [5] }""", "is no object")]
    [InlineData("""{ "kind": "PodList", "items": [] }""", "the kind \"PodList\"")]
    public void SomethingElseIsRefused(string text, string expected)
    {
        var message = Assert.Throws<CollectionException>(() => Read(text)).Message;

        Assert.Contains(expected, message, StringComparison.Ordinal);
        Assert.Contains("kubectl get pods,cronjobs --output json", message, StringComparison.Ordinal);
    }

    private static RunningContainers Read(string json) => RunningContainerReader.Read(Encoding.UTF8.GetBytes(json));

    private static IEnumerable<string> Show(RunningContainers list) => list.Containers.Select(x => x.ToString()).Order(StringComparer.Ordinal);
}
