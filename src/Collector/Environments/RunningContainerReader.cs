using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Uploads;

namespace Yextly.Vardhall.Collector.Environments;

/// <summary>Reads what "kubectl get pods,cronjobs --output json", "docker ps --no-trunc --format json" and "docker inspect" write. Only names of images are taken from it.</summary>
internal static class RunningContainerReader
{
    private const string Expected = "It has to be what \"kubectl get pods,cronjobs --output json\", \"docker ps --no-trunc --format json\" or \"docker inspect\" writes";
    private const string DockerHub = "docker.io";

    private static readonly string[] _kinds = ["container", "initContainer", "ephemeralContainer"];

    /// <exception cref="CollectionException">It is something else, or nothing runs in it.</exception>
    public static RunningContainers Read(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var images = new List<string>();
        try
        {
            foreach (var value in Parse(content))
            {
                foreach (var item in value is JsonArray list ? [.. list] : new[] { value })
                {
                    images.AddRange(ReadItem(item as JsonObject ?? throw new CollectionException($"The list cannot be used. {Expected}.")));
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new CollectionException($"The list cannot be read: {SbomUpload.Show(ex.Message)} {Expected}.", ex);
        }

        var containers = new HashSet<ContainerReference>();
        var unnamed = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var image in images)
        {
            if (FindName(image) is { } container)
            {
                containers.Add(container);
            }
            else
            {
                unnamed.Add(SbomUpload.Show(image));
            }
        }

        return (containers.Count + unnamed.Count) == 0
            ? throw new CollectionException($"Nothing in the list runs. {Expected}.")
            : new RunningContainers(containers, [.. unnamed]);
    }

    /// <summary>The full name of an image, by the rules of Docker and Kubernetes: without a registry, it is from Docker Hub, and without a tag, it is "latest".</summary>
    /// <returns>Null when it has no name or no tag, so no SBOM can be found for it.</returns>
    internal static ContainerReference? FindName(string image)
    {
        var digest = image.IndexOf('@', StringComparison.Ordinal);
        var name = digest < 0 ? image : image[..digest];
        // A port is before the last "/", and a tag after it
        var separator = name.IndexOf(':', name.LastIndexOf('/') + 1);
        var tag = separator >= 0 ? name[(separator + 1)..] : digest < 0 ? "latest" : null;
        // The tag cannot be read from the digest. An image that lost its name has only its number
        if ((tag == null) || IsNumber(image))
        {
            return null;
        }

        var repository = AddRegistry(separator >= 0 ? name[..separator] : name);
        try
        {
            SbomUpload.CheckContainer(repository, tag);
        }
        catch (CollectionException)
        {
            return null;
        }

        return new ContainerReference { Name = repository, Version = tag };
    }

    private static string AddRegistry(string name)
    {
        var end = name.IndexOf('/', StringComparison.Ordinal);
        var registry = HasRegistry(name) ? name[..end].ToLowerInvariant() : DockerHub;
        var repository = (HasRegistry(name) ? name[(end + 1)..] : name).ToLowerInvariant();
        registry = registry == "index.docker.io" ? DockerHub : registry;
        return (registry == DockerHub) && !repository.Contains('/', StringComparison.Ordinal) ? $"{registry}/library/{repository}" : $"{registry}/{repository}";
    }

    // The first part is a registry only with a dot, a port or a capital letter, or as localhost. Otherwise it is a folder of Docker Hub
    private static bool HasRegistry(string name)
    {
        var end = name.IndexOf('/', StringComparison.Ordinal);
        return (end > 0) && (name.AsSpan(0, end).ContainsAny('.', ':') || name[..end].Any(char.IsAsciiLetterUpper) || (name[..end] == "localhost"));
    }

    // "sha256:" and the whole number, or the first 12 digits as "docker ps" writes them
    private static bool IsNumber(string image)
    {
        var number = image.StartsWith("sha256:", StringComparison.Ordinal) ? image["sha256:".Length..] : image;
        return (number.Length is 12 or 64) && number.All(char.IsAsciiHexDigitLower);
    }

    private static List<JsonNode?> Parse(byte[] content)
    {
        // Windows PowerShell writes a file in UTF-16
        using var reader = new StreamReader(new MemoryStream(content), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var json = Encoding.UTF8.GetBytes(reader.ReadToEnd());

        // "docker ps" writes one object in each line
        var values = new List<JsonNode?>();
        var parser = new Utf8JsonReader(json, new JsonReaderOptions { AllowMultipleValues = true });
        while (parser.Read())
        {
            values.Add(JsonNode.Parse(ref parser));
        }

        return values;
    }

    private static IEnumerable<string> ReadItem(JsonObject item)
    {
        switch (GetText(item, "kind"))
        {
            case "List":
                return (item["items"] as JsonArray ?? []).SelectMany(x => ReadItem(x as JsonObject ?? throw new CollectionException($"The list has an entry that is no object. {Expected}.")));

            case "Pod":
                // Such a pod stays in the list after its end
                return GetText(item["status"], "phase") is "Succeeded" or "Failed" ? [] : ReadPod(item["spec"], item["status"]);

            case "CronJob":
                // Between two runs, it has no pod
                return item["spec"]?["suspend"]?.GetValue<bool>() == true ? [] : ReadPod(item["spec"]?["jobTemplate"]?["spec"]?["template"]?["spec"], null);

            case { } other:
                throw new CollectionException($"The list has an entry of the kind \"{SbomUpload.Show(other)}\", which does not say what runs. {Expected}.");
        }

        // A short list shows an image with a digest like one without a tag, and then another one would be found
        if (GetText(item, "ID") is { Length: < 64 })
        {
            throw new CollectionException("The list of Docker is shortened, so it does not say which images have only a digest. Add --no-trunc, as in \"docker ps --no-trunc --format json\".");
        }

        // "docker inspect" has the name in "Config", and the number in "Image". Somebody can have started it by the first digits of the number
        var image = GetText(item["Config"], "Image") ?? GetText(item, "Image") ?? throw new CollectionException($"An entry of the list has no image. {Expected}.");
        image = GetText(item, "Image") is { } number && number.StartsWith($"sha256:{image}", StringComparison.Ordinal) ? number : image;
        var state = item["State"] is JsonObject details ? GetText(details, "Status") : GetText(item, "State");
        return state is "exited" or "stopped" or "dead" or "created" or "configured" or "removing" ? [] : [image];
    }

    private static List<string> ReadPod(JsonNode? spec, JsonNode? status)
    {
        var images = new List<string>();
        foreach (var kind in _kinds)
        {
            var started = (status?[$"{kind}Statuses"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            foreach (var item in spec?[$"{kind}s"] as JsonArray ?? [])
            {
                var image = GetText(item, "image") ?? throw new CollectionException($"A container of a pod has no image. {Expected}.");
                images.Add(image);
                images.AddRange(FindNameOfNode(image, started.Where(x => (GetText(x, "name") is { } name) && (name == GetText(item, "name"))).Select(x => GetText(x, "image")).FirstOrDefault()));
            }
        }

        return images.Count > 0 ? images : throw new CollectionException($"A pod in the list has no container. {Expected}.");
    }

    // A node can take a short name from another registry than Docker Hub, and says it in the state of the container. But it can also say
    // another name that it has for the same image. Nobody can tell which, so both count, and nothing that runs is missing
    private static IEnumerable<string> FindNameOfNode(string image, string? started)
    {
        if (HasRegistry(image) || (started == null) || !HasRegistry(started) || (FindName(image) is not { } wanted) || (FindName(started) is not { } found))
        {
            yield break;
        }

        var name = image.Split('@')[0].Split(':')[0];
        if ((found.Version == wanted.Version) && found.Name.EndsWith($"/{name}", StringComparison.OrdinalIgnoreCase))
        {
            yield return found.ToString();
        }
    }

    private static string? GetText(JsonNode? item, string name)
    {
        var text = (item as JsonObject)?[name]?.GetValue<string>();
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }
}

/// <param name="Containers">What runs, each once.</param>
/// <param name="Unnamed">The images that no SBOM can be found for, because they have no name or no tag.</param>
internal sealed record RunningContainers(IReadOnlySet<ContainerReference> Containers, IReadOnlyList<string> Unnamed);
