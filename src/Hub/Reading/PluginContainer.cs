using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Grpc.Net.Client;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Uploads;
using Yextly.Vardhall.Hub.FalseAlarms;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Web.Client.Contracts;
using V1 = Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Hub.Reading;

/// <summary>Asks the plugins in one container, and turns their answers into what the pages are made of.</summary>
internal sealed partial class PluginContainer : IDisposable
{
    private const int MaximumReason = 500;
    private const int MaximumId = 100;

    // Enough to find the cause. The problems in the answer still name all of them
    private const int MaximumCauses = 20;

    // A gRPC server takes messages up to 4 MB when nobody changes that
    private const int PartSize = 1024 * 1024;

    private static readonly TimeSpan _shortWait = TimeSpan.FromSeconds(15);

    // Everything at once. A large source needs a while
    private static readonly TimeSpan _longWait = TimeSpan.FromMinutes(5);

    private readonly Uri _address;
    private readonly string _key;
    private readonly string _source;
    private const string Fixes = "fixes";

    // With which age each plugin answered last. Not known after a start, and then the kept answer is good until it ends
    private readonly ConcurrentDictionary<string, TimeSpan> _fixesAges = new(StringComparer.Ordinal);
    private readonly AnswerCache _cache;
    private readonly ILogger _logger;
    private readonly GrpcChannel _channel;
    private readonly V1.PluginHost.PluginHostClient _host;
    private readonly V1.Inventory.InventoryClient _inventory;
    private readonly V1.CveFindings.CveFindingsClient _findings;
    private readonly V1.Lifecycle.LifecycleClient _lifecycle;
    private readonly V1.Platforms.PlatformsClient _platforms;
    private readonly V1.Fixes.FixesClient _fixes;

    public PluginContainer(Uri address, string key, int position, AnswerCache cache, ILogger<PluginContainer> logger)
    {
        _address = address;
        _key = key;
        _source = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address.AbsoluteUri)));
        _cache = cache;
        _logger = logger;
        Label = $"Plugin container {position}";
        _channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions
        {
            // A redirect or a proxy could send the key to another server
            HttpHandler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(10), EnableMultipleHttp2Connections = true },
            DisposeHttpClient = true,
            MaxReconnectBackoff = TimeSpan.FromSeconds(5),
        });
        _host = new V1.PluginHost.PluginHostClient(_channel);
        _inventory = new V1.Inventory.InventoryClient(_channel);
        _findings = new V1.CveFindings.CveFindingsClient(_channel);
        _lifecycle = new V1.Lifecycle.LifecycleClient(_channel);
        _platforms = new V1.Platforms.PlatformsClient(_channel);
        _fixes = new V1.Fixes.FixesClient(_channel);
    }

    /// <summary>Its place in the settings. A page or a log cannot say the address.</summary>
    public string Label { get; }

    /// <summary>Always asked, because it says whether the container works. The kept answer is for the time when it does not.</summary>
    public Task<CachedAnswer<IReadOnlyList<V1.PluginDescription>>> DescribeAsync(CancellationToken cancellationToken) => _cache.GetAsync(
        new Question<V1.HostDescription, IReadOnlyList<V1.PluginDescription>>
        {
            Key = new AnswerKey(_source, "", "plugins"),
            Parser = V1.HostDescription.Parser,
            Create = ReadDescriptions,
            AskAsync = x => AskAsync(Label, async () =>
            {
                using var call = _host.DescribeAsync(new V1.DescribeRequest(), CreateOptions(_shortWait, x));
                List<V1.HostDescription> parts = [await call.ConfigureAwait(false)];
                return PluginReply<V1.HostDescription, IReadOnlyList<V1.PluginDescription>>.Create(parts, ReadDescriptions(parts), null);
            }, x),
        },
        null,
        cancellationToken);

    /// <param name="plugin">The plugin to ask.</param>
    /// <param name="refusal">Why it cannot be asked now. Null when it can.</param>
    /// <param name="cancellationToken">Stops the waiting.</param>
    public Task<CachedAnswer<InventoryAnswer>> ReadBuildsAsync(V1.PluginDescription plugin, string? refusal, CancellationToken cancellationToken) => ReadAsync(
        plugin, "builds", refusal, V1.BuildsPart.Parser, x => _inventory.GetBuilds(new V1.BuildsRequest { PluginId = plugin.Id }, x), x => x.Validity, CreateInventory, cancellationToken);

    /// <summary>As they are now, for who changes them. A kept answer would undo what somebody did a minute ago.</summary>
    /// <exception cref="PluginFailureException">The plugin did not answer.</exception>
    public Task<InventoryAnswer> ReadCurrentBuildsAsync(V1.PluginDescription plugin, CancellationToken cancellationToken) => AskAsync(plugin.Name, async () =>
    {
        using var call = _inventory.GetBuilds(new V1.BuildsRequest { PluginId = plugin.Id }, CreateOptions(_longWait, cancellationToken));
        return CreateInventory(await call.ResponseStream.ReadAllAsync(cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false));
    }, cancellationToken);

    /// <exception cref="PluginFailureException">They were never read.</exception>
    public async Task<IReadOnlyList<BuildComponent>> ReadComponentsAsync(V1.PluginDescription plugin, HubProject build, CancellationToken cancellationToken)
    {
        // With the time of the import, because a new SBOM has other components. The old ones stay true for the old one, also when the plugin fails
        // The 2 is for what an answer has. One from before the operating systems would hide them for a month
        var question = $"components/2/{build.Uuid}/{build.LastImport?.UtcTicks}";
        var (answer, failure, _) = await ReadAsync(
            plugin,
            question,
            null,
            V1.ComponentsPart.Parser,
            x => _inventory.GetComponents(new V1.ComponentsRequest { PluginId = plugin.Id, BuildId = build.Uuid.ToString() }, x),
            x => x.Validity,
            x => (IReadOnlyList<BuildComponent>)[.. x.Where(c => c.PartCase == V1.ComponentsPart.PartOneofCase.Component).Select(c => new BuildComponent(CreateName(c.Component.Component), c.Component.IsIdentified, c.Component.IsFile, c.Component.Cpe.Length == 0 ? null : c.Component.Cpe, c.Component.IsOperatingSystem))],
            cancellationToken).ConfigureAwait(false);
        return answer?.Content ?? throw new PluginFailureException(failure!);
    }

    /// <returns>No items when there are more than the limit.</returns>
    public Task<(IReadOnlyList<(ComponentName Component, Guid Build)> Items, int Total)> FindComponentsAsync(V1.PluginDescription plugin, string text, int limit, CancellationToken cancellationToken) =>
        AskAsync<(IReadOnlyList<(ComponentName Component, Guid Build)> Items, int Total)>(plugin.Name, async () =>
        {
            var items = new List<(ComponentName Component, Guid Build)>();
            int? total = null;

            using var call = _inventory.FindComponents(new V1.ComponentSearchRequest { PluginId = plugin.Id, Text = text, Limit = limit }, CreateOptions(_longWait, cancellationToken));
            await foreach (var part in call.ResponseStream.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                switch (part.PartCase)
                {
                    case V1.ComponentSearchPart.PartOneofCase.Total:
                        total = part.Total;
                        break;
                    case V1.ComponentSearchPart.PartOneofCase.Component:
                        items.Add((CreateName(part.Component.Component), Guid.Parse(part.Component.BuildId)));
                        break;
                    default:
                        // A newer plugin can send more
                        break;
                }
            }

            return (items, total ?? throw new FormatException("The search has no total."));
        }, cancellationToken);

    /// <returns>Null when the plugin does not offer it. No items when more builds than the limit have it.</returns>
    public Task<(IReadOnlyList<(Guid Build, string Path)>? Items, int Total)> FindFilesAsync(V1.PluginDescription plugin, string purl, int limit, CancellationToken cancellationToken) =>
        AskAsync<(IReadOnlyList<(Guid Build, string Path)>? Items, int Total)>(plugin.Name, async () =>
        {
            var items = new List<(Guid Build, string Path)>();
            int? total = null;

            using var call = _inventory.FindFiles(new V1.FileSearchRequest { PluginId = plugin.Id, Purl = purl, Limit = limit }, CreateOptions(_longWait, cancellationToken));
            try
            {
                await foreach (var part in call.ResponseStream.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                {
                    switch (part.PartCase)
                    {
                        case V1.FileSearchPart.PartOneofCase.Total:
                            total = part.Total;
                            break;
                        case V1.FileSearchPart.PartOneofCase.File:
                            items.Add((Guid.Parse(part.File.BuildId), part.File.Path));
                            break;
                        default:
                            // A newer plugin can send more
                            break;
                    }
                }
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.Unimplemented)
            {
                // An older plugin, which is no failure
                return (null, 0);
            }

            return (items, total ?? throw new FormatException("The search has no total."));
        }, cancellationToken);

    /// <param name="plugin">The plugin to ask.</param>
    /// <param name="refusal">Why it cannot be asked now. Null when it can.</param>
    /// <param name="cancellationToken">Stops the waiting.</param>
    public Task<CachedAnswer<FindingsAnswer>> ReadFindingsAsync(V1.PluginDescription plugin, string? refusal, CancellationToken cancellationToken) => ReadAsync(
        plugin, "findings", refusal, V1.FindingsPart.Parser, x => _findings.GetFindings(new V1.FindingsRequest { PluginId = plugin.Id }, x), x => x.Validity, x => CreateFindings(plugin.Name, x), cancellationToken);

    /// <summary>All the support dates that a plugin knows.</summary>
    /// <param name="plugin">The plugin to ask.</param>
    /// <param name="refusal">Why it cannot be asked now. Null when it can.</param>
    /// <param name="cancellationToken">Stops the waiting.</param>
    public Task<CachedAnswer<SupportAnswer>> ReadSupportAsync(V1.PluginDescription plugin, string? refusal, CancellationToken cancellationToken) => ReadAsync(
        plugin, "products", refusal, V1.LifecyclePart.Parser, x => _lifecycle.GetProducts(new V1.ProductsRequest { PluginId = plugin.Id }, x), x => x.Validity, CreateSupport, cancellationToken);

    /// <summary>Everything that a platform removes.</summary>
    /// <param name="plugin">The plugin of the platform.</param>
    /// <param name="refusal">Why it cannot be asked now. Null when it can.</param>
    /// <param name="cancellationToken">Stops the waiting.</param>
    public Task<CachedAnswer<Platform>> ReadPlatformAsync(V1.PluginDescription plugin, string? refusal, CancellationToken cancellationToken) => ReadAsync(
        plugin, "retirements", refusal, V1.RetirementsPart.Parser, x => _platforms.GetRetirements(new V1.RetirementsRequest { PluginId = plugin.Id }, x), x => x.Validity, x => CreatePlatform(plugin, x), cancellationToken);

    /// <summary>Everything that a plugin knows about fixes.</summary>
    /// <param name="plugin">The plugin to ask.</param>
    /// <param name="maximumAge">Fixes that nobody confirmed for longer are not used.</param>
    /// <param name="refusal">Why it cannot be asked now. Null when it can.</param>
    /// <param name="cancellationToken">Stops the waiting.</param>
    public Task<CachedAnswer<FixesAnswer>> ReadFixesAsync(V1.PluginDescription plugin, TimeSpan maximumAge, string? refusal, CancellationToken cancellationToken)
    {
        // The plugin leaves out what is too old, so its last answer is not the one to this question after a change
        var isChanged = _fixesAges.GetOrAdd(plugin.Id, maximumAge) != maximumAge;
        return ReadAsync(
            plugin,
            Fixes,
            refusal,
            V1.FixesPart.Parser,
            x => _fixes.GetFixes(new V1.FixesRequest { PluginId = plugin.Id, MaximumAge = maximumAge.ToDuration() }, x),
            x => x.Validity,
            x => CreateFixes(plugin.Name, x),
            cancellationToken,
            $"{maximumAge.Days}",
            isChanged,
            () => _fixesAges[plugin.Id] = maximumAge);
    }

    /// <returns>No names when the plugin does not know the vulnerability.</returns>
    public Task<(IReadOnlyList<string> Names, IReadOnlyList<Guid> Builds)> FindVulnerabilityAsync(V1.PluginDescription plugin, string number, CancellationToken cancellationToken) =>
        AskAsync<(IReadOnlyList<string> Names, IReadOnlyList<Guid> Builds)>(plugin.Name, async () =>
        {
            using var call = _findings.FindVulnerabilityAsync(new V1.VulnerabilityRequest { PluginId = plugin.Id, Number = number }, CreateOptions(_longWait, cancellationToken));
            var affected = await call.ConfigureAwait(false);
            return (affected.IsKnown ? [.. affected.Numbers.DefaultIfEmpty(number)] : [], [.. affected.BuildIds.Select(Guid.Parse)]);
        }, cancellationToken);

    /// <returns>The id to ask for the end of the import, or why the SBOM is refused.</returns>
    public Task<(Guid? Id, string Refusal)> UploadAsync(V1.PluginDescription plugin, SbomUpload upload, CancellationToken cancellationToken) => AskAsync<(Guid? Id, string Refusal)>(plugin.Name, async () =>
    {
        using var call = _inventory.Upload(CreateOptions(_longWait, cancellationToken));
        var isSent = false;
        try
        {
            var header = new V1.UploadHeader { PluginId = plugin.Id, Name = upload.Name, Version = upload.Version, IsNewest = upload.IsLatest, VersionLine = upload.Line ?? "" };
            await call.RequestStream.WriteAsync(new V1.UploadPart { Header = header }, cancellationToken).ConfigureAwait(false);
            for (var start = 0; start < upload.Content.Length; start += PartSize)
            {
                var part = upload.Content.Slice(start, Math.Min(PartSize, upload.Content.Length - start));
                await call.RequestStream.WriteAsync(new V1.UploadPart { Content = UnsafeByteOperations.UnsafeWrap(part) }, cancellationToken).ConfigureAwait(false);
            }

            await call.RequestStream.CompleteAsync().ConfigureAwait(false);
            isSent = true;
        }
        catch (Exception ex) when (ex is RpcException or InvalidOperationException)
        {
            // The plugin answered before it had everything. Its answer says why
        }

        var result = await call.ConfigureAwait(false);
        return result.Refusal.Length > 0 ? (null, Clean(result.Refusal))
            : isSent ? (Guid.Parse(result.UploadId), "")
            : throw new FormatException("The upload was accepted before it was complete.");
    }, cancellationToken);

    public Task<ImportState> GetUploadStateAsync(V1.PluginDescription plugin, Guid id, CancellationToken cancellationToken) => AskAsync(plugin.Name, async () =>
    {
        using var call = _inventory.GetUploadAsync(new V1.UploadStateRequest { PluginId = plugin.Id, UploadId = id.ToString() }, CreateOptions(_shortWait, cancellationToken));
        return (await call.ConfigureAwait(false)).State switch
        {
            V1.UploadState.Imported => ImportState.Completed,
            V1.UploadState.Failed => ImportState.Failed,
            V1.UploadState.Unspecified => ImportState.Unknown,
            _ => ImportState.Running,
        };
    }, cancellationToken);

    /// <returns>Why this one build stays as it was. Null when it was marked.</returns>
    public Task<string?> MarkBuildAsync(V1.PluginDescription plugin, Guid build, IEnumerable<string> environments, bool isActive, bool isRetired, CancellationToken cancellationToken) => AskAsync(plugin.Name, async () =>
    {
        var request = new V1.MarkBuildRequest { PluginId = plugin.Id, BuildId = build.ToString(), Environments = { environments }, IsActive = isActive, IsClosed = isRetired };
        using var call = _inventory.MarkBuildAsync(request, CreateOptions(_longWait, cancellationToken));
        var refusal = (await call.ConfigureAwait(false)).Refusal;
        return refusal.Length > 0 ? Clean(refusal) : null;
    }, cancellationToken);

    public void Dispose() => _channel.Dispose();

    private Task<CachedAnswer<T>> ReadAsync<TPart, T>(
        V1.PluginDescription plugin,
        string question,
        string? refusal,
        MessageParser<TPart> parser,
        Func<CallOptions, AsyncServerStreamingCall<TPart>> ask,
        Func<TPart, V1.Validity?> findValidity,
        Func<IReadOnlyList<TPart>, T> create,
        CancellationToken cancellationToken,
        string details = "",
        bool isChanged = false,
        Action? answered = null)
        where TPart : IMessage<TPart> => _cache.GetAsync(
        new Question<TPart, T>
        {
            Key = new AnswerKey(_source, plugin.Id, question),
            Details = details,
            IsChanged = isChanged,
            // The time of fixes is the one of the oldest release, and a release can be back that was missing
            ReplacesNewer = question == Fixes,
            Parser = parser,
            Create = create,
            FindCause = x => FindFailure(x) is { } failure ? CreateCause(failure) : null,
            AskAsync = x => AskAsync(plugin.Name, async () =>
            {
                var parts = new List<TPart>();
                var causes = 0;
                using var call = ask(CreateOptions(_longWait, x));
                await foreach (var part in call.ResponseStream.ReadAllAsync(x).ConfigureAwait(false))
                {
                    if (part is V1.FindingsPart { PartCase: V1.FindingsPart.PartOneofCase.Problem } findings)
                    {
                        // Before it is kept, and not only before it is shown
                        findings.Problem = Clean(findings.Problem);
                    }

                    if (part is V1.LifecyclePart { PartCase: V1.LifecyclePart.PartOneofCase.Problem } support)
                    {
                        support.Problem = Clean(support.Problem);
                    }

                    if (part is V1.RetirementsPart { PartCase: V1.RetirementsPart.PartOneofCase.Problem } retirements)
                    {
                        retirements.Problem = Clean(retirements.Problem);
                    }

                    if (part is V1.FixesPart { PartCase: V1.FixesPart.PartOneofCase.Problem } fixes)
                    {
                        fixes.Problem = Clean(fixes.Problem);
                    }

                    if (FindFailure(part) is { } failure)
                    {
                        if (++causes > MaximumCauses)
                        {
                            continue;
                        }

                        failure.Source = Clean(failure.Source);
                    }

                    parts.Add(part);
                }

                var reply = PluginReply<TPart, T>.Create(parts, create(parts), parts.Select(findValidity).SingleOrDefault(v => v != null));
                answered?.Invoke();
                return reply;
            }, x),
        },
        refusal,
        cancellationToken);

    // The real time, because the answer comes from another process
    private CallOptions CreateOptions(TimeSpan wait, CancellationToken cancellationToken) =>
        new(new Metadata { { "authorization", $"Bearer {_key}" } }, DateTime.UtcNow.Add(wait), cancellationToken);

    private async Task<T> AskAsync<T>(string name, Func<Task<T>> ask, CancellationToken cancellationToken)
    {
        try
        {
            return await ask().ConfigureAwait(false);
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested && (ex is RpcException or OperationCanceledException))
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (RpcException ex)
        {
            LogFailure(Label, ex.StatusCode, FindConnectionError(ex)?.ToString() ?? Clean(ex.Status.Detail));
            throw new PluginFailureException(Explain(name, ex), CanPassByItself(ex)) { Cause = SourceFailures.Read(ex.Trailers) is { } failure ? CreateCause(failure) : null };
        }
        catch (Exception ex) when (ex is FormatException or KeyNotFoundException or ArgumentException or InvalidOperationException)
        {
            LogFailure(Label, StatusCode.DataLoss, ex.GetType().Name);
            throw new PluginFailureException($"The answer of {name} could not be used.");
        }
    }

    private static V1.SourceFailure? FindFailure<TPart>(TPart part) => part switch
    {
        V1.FindingsPart x => x.Failure,
        V1.LifecyclePart x => x.Failure,
        V1.RetirementsPart x => x.Failure,
        V1.FixesPart x => x.Failure,
        _ => null,
    };

    private PluginFailure CreateCause(V1.SourceFailure failure) => new()
    {
        Source = Clean(failure.Source),
        Kind = failure.Kind switch
        {
            V1.SourceFailureKind.NameNotFound => PluginFailureKind.NameNotFound,
            V1.SourceFailureKind.NoConnection => PluginFailureKind.NoConnection,
            V1.SourceFailureKind.NoSecureConnection => PluginFailureKind.NoSecureConnection,
            V1.SourceFailureKind.Proxy => PluginFailureKind.Proxy,
            V1.SourceFailureKind.Timeout => PluginFailureKind.Timeout,
            V1.SourceFailureKind.HttpStatus => PluginFailureKind.HttpStatus,
            V1.SourceFailureKind.UnusableAnswer => PluginFailureKind.UnusableAnswer,
            V1.SourceFailureKind.NotLoaded => PluginFailureKind.NotLoaded,
            // A newer plugin can say more
            _ => PluginFailureKind.Unknown,
        },
        HttpStatus = failure.HasHttpStatus && (failure.HttpStatus is >= 100 and <= 599) ? failure.HttpStatus : null,
        AttemptedAt = ReadTime(failure.AttemptedAt),
        NextAttemptAt = ReadTime(failure.NextAttemptAt),
    };

    // A wrong time in a detail must not cost the whole answer
    private static DateTimeOffset? ReadTime(Timestamp? time)
    {
        try
        {
            return time?.ToDateTimeOffset();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private string Explain(string name, RpcException exception) => exception.StatusCode switch
    {
        StatusCode.DeadlineExceeded => $"{name} did not answer in time.",
        StatusCode.Unauthenticated => $"{name} does not accept the key of Vardhall.",
        _ when FindConnectionError(exception) is { } error => error == HttpRequestError.SecureConnectionError ? $"There is no secure connection to {name}. Its certificate is not accepted, or it does not use HTTPS." : $"{name} cannot be reached.",
        // The words of the plugin are for people. The other codes are not from a plugin, or say nothing useful
        StatusCode.Unavailable or StatusCode.FailedPrecondition when exception.Status is { DebugException: null, Detail.Length: > 0 } => Clean(exception.Status.Detail),
        StatusCode.Unavailable => $"{name} cannot be reached.",
        StatusCode.Unimplemented => $"{name} does not answer as a plugin, or is too old to do this.",
        _ => $"{name} failed. Its log says why.",
    };

    private static bool CanPassByItself(RpcException exception) => FindConnectionError(exception) is { } error
        ? error != HttpRequestError.SecureConnectionError
        : exception.StatusCode is StatusCode.DeadlineExceeded or StatusCode.Unavailable;

    // The message of such an error has the address in it
    private static HttpRequestError? FindConnectionError(RpcException exception)
    {
        for (var inner = exception.Status.DebugException; inner != null; inner = inner.InnerException)
        {
            if (inner is HttpRequestException request)
            {
                return request.HttpRequestError;
            }
        }

        return null;
    }

    // A plugin of somebody else can break the rules of the contract
    private string Clean(string text)
    {
        // Cut at the end, or a part of the key could stay
        var clean = text.Replace(_key, "(key)", StringComparison.Ordinal);

        // A host without a point can be the name of the plugin too, which belongs into the message
        clean = new[] { _address.Authority, _address.Host }
            .Where(x => x.Contains('.', StringComparison.Ordinal) || x.Contains(':', StringComparison.Ordinal))
            .Aggregate(clean, (x, address) => x.Replace(address, "(address)", StringComparison.OrdinalIgnoreCase));
        return new string([.. clean.Take(MaximumReason).Select(x => char.IsControl(x) ? ' ' : x)]);
    }

    private static List<V1.PluginDescription> ReadDescriptions(IReadOnlyList<V1.HostDescription> parts)
    {
        var plugins = parts.Single().Plugins;
        // Without any, the container would disappear from all pages without a word
        return (plugins.Count == 0) || plugins.Any(x => (x.Id.Length is 0 or > MaximumId) || (x.Name.Length == 0)) ? throw new FormatException("A plugin has no usable id or no name.") : [.. plugins];
    }

    private static InventoryAnswer CreateInventory(IReadOnlyList<V1.BuildsPart> parts)
    {
        var projects = new List<HubProject>();
        var bundles = new List<Bundle>();

        foreach (var build in parts.Where(x => x.PartCase == V1.BuildsPart.PartOneofCase.Build).Select(x => x.Build))
        {
            var project = CreateProject(build);
            projects.Add(project);
            if (project.IsBundle)
            {
                bundles.Add(new Bundle
                {
                    Project = project,
                    Containers = build.Containers.ToDictionary(
                        x => new ContainerReference { Name = x.Name, Version = x.Version },
                        x => (IReadOnlySet<ApplicationReference>)x.Applications.Select(a => new ApplicationReference { Name = a.Name, Version = a.Version }).ToHashSet()),
                });
            }
        }

        return projects.DistinctBy(x => x.Uuid).Count() == projects.Count ? new InventoryAnswer(projects, bundles) : throw new FormatException("Two builds have the same id.");
    }

    private static FindingsAnswer CreateFindings(string plugin, IReadOnlyList<V1.FindingsPart> parts)
    {
        var vulnerabilities = new Dictionary<string, IReadOnlyList<Vulnerability>>(StringComparer.Ordinal);
        var findings = new List<Finding>();
        var builds = new Dictionary<Guid, BuildCheck>();
        var uncheckedComponents = new List<UncheckedComponent>();
        var problems = new List<string>();

        foreach (var part in parts)
        {
            switch (part.PartCase)
            {
                case V1.FindingsPart.PartOneofCase.Vulnerability:
                    vulnerabilities.Add(part.Vulnerability.Id, CreateVulnerabilities(part.Vulnerability));
                    break;
                case V1.FindingsPart.PartOneofCase.Build:
                    builds.Add(Guid.Parse(part.Build.BuildId), new BuildCheck(part.Build.Outcome == V1.Outcome.Checked, part.Build.KnowsUnchecked));
                    break;
                case V1.FindingsPart.PartOneofCase.Finding:
                    findings.AddRange(vulnerabilities[part.Finding.VulnerabilityId].Select(x => new Finding
                    {
                        Project = Guid.Parse(part.Finding.BuildId),
                        Component = CreateName(part.Finding.Component),
                        Vulnerability = x,
                        Analyzer = part.Finding.FoundBy.Length == 0 ? null : part.Finding.FoundBy,
                        FoundAt = part.Finding.FoundAt?.ToDateTimeOffset(),
                        Plugin = plugin,
                        SourcePackage = part.Finding.SourcePackage is { Release.Length: > 0, Name.Length: > 0, Version.Length: > 0 } source ? new SourcePackage(source.Release, source.Name, source.Version) : null,
                        HasOnlyPreviews = part.Finding.HasHasOnlyPreviews ? part.Finding.HasOnlyPreviews : null,
                    }));
                    break;
                case V1.FindingsPart.PartOneofCase.Unchecked:
                    uncheckedComponents.Add(new UncheckedComponent(Guid.Parse(part.Unchecked.BuildId), CreateName(part.Unchecked.Component), part.Unchecked.IsIdentified, part.Unchecked.HasNoPublicSource));
                    break;
                case V1.FindingsPart.PartOneofCase.Problem:
                    problems.Add(part.Problem);
                    break;
                default:
                    // A newer plugin can send more
                    break;
            }
        }

        return new FindingsAnswer { Findings = findings, Builds = builds, Unchecked = uncheckedComponents.Distinct().ToLookup(x => x.Project), Problems = problems };
    }

    private static SupportAnswer CreateSupport(IReadOnlyList<V1.LifecyclePart> parts)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        List<V1.LifecycleProduct> products = [.. parts.Where(x => x.PartCase == V1.LifecyclePart.PartOneofCase.Product).Select(x => x.Product)];
        products.ForEach(x => hash.AppendData(x.ToByteArray()));
        return products.DistinctBy(x => x.Id).Count() == products.Count
            ? new SupportAnswer([.. products.Select(SupportProduct.Create)], [.. parts.Where(x => x.PartCase == V1.LifecyclePart.PartOneofCase.Problem).Select(x => x.Problem)], Convert.ToHexString(hash.GetHashAndReset()))
            : throw new FormatException("Two products have the same id.");
    }

    private static Platform CreatePlatform(V1.PluginDescription plugin, IReadOnlyList<V1.RetirementsPart> parts)
    {
        var prefix = parts.Select(x => x.Platform).OfType<V1.Platform>().Single().PurlPrefix;
        // Only a type, such as pkg:generic/, would take the products of others
        if (!prefix.StartsWith("pkg:", StringComparison.Ordinal) || !prefix.EndsWith('/') || (prefix.Split('/', StringSplitOptions.RemoveEmptyEntries).Length < 2))
        {
            throw new FormatException("The parts of the platform cannot be told from products.");
        }

        List<V1.Retirement> retirements = [.. parts.Select(x => x.Retirement).OfType<V1.Retirement>()];
        if (retirements.DistinctBy(x => x.Id).Count() != retirements.Count)
        {
            throw new FormatException("Two retirements have the same id.");
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(prefix));
        retirements.ForEach(x => hash.AppendData(x.ToByteArray()));
        return new Platform(plugin.Id, plugin.Name, prefix, [.. retirements.Select(x => Retirement.Create(plugin.Id, prefix, x))], [.. parts.Where(x => x.PartCase == V1.RetirementsPart.PartOneofCase.Problem).Select(x => x.Problem)], Convert.ToHexString(hash.GetHashAndReset()));
    }

    private static FixesAnswer CreateFixes(string plugin, IReadOnlyList<V1.FixesPart> parts)
    {
        var fixes = new List<(string, string, string, KnownFix)>();
        foreach (var package in parts.Where(x => x.PartCase == V1.FixesPart.PartOneofCase.Package).Select(x => x.Package))
        {
            fixes.AddRange(package.Fixes.Select(x => x.Version.Length == 0
                ? throw new FormatException("A fix has no version.")
                : (package.Release, package.Name, x.Number, new KnownFix(x.Version, SupportProduct.ReadLink(x.Link), plugin))));
        }

        return new FixesAnswer(fixes, [.. parts.Where(x => x.PartCase == V1.FixesPart.PartOneofCase.Problem).Select(x => x.Problem)]);
    }

    private static HubProject CreateProject(V1.Build build) => new()
    {
        Uuid = Guid.Parse(build.Id),
        Name = build.Name,
        Version = build.Version.Length == 0 ? null : build.Version,
        IsContainer = build.Kind == V1.BuildKind.Container,
        IsBundle = build.Kind == V1.BuildKind.Bundle,
        IsCluster = build.Kind == V1.BuildKind.Cluster,
        IsVm = build.Kind == V1.BuildKind.Vm,
        IsEmpty = (build.Kind == V1.BuildKind.Unspecified) && (build.SbomImportedAt == null),
        IsLatest = build.IsNewest,
        IsActive = build.IsActive,
        LastImport = build.SbomImportedAt?.ToDateTimeOffset(),
        LastAnalysis = build.CheckedAt?.ToDateTimeOffset(),
        Tags =
        [
            .. build.Environments.Select(x => EnvironmentTags.Prefix + x),
            .. build.VersionLines.Select(x => VersionLines.TagPrefix + x),
            .. build.IsClosed ? new[] { VersionLines.PruneTag } : [],
        ],
    };

    private static ComponentName CreateName(V1.Component? component) => component == null ? throw new FormatException("A component is missing.") : new ComponentName
    {
        Name = component.Name,
        Version = component.Version,
        Purl = component.Purl.Length == 0 ? null : component.Purl,
    };

    /// <returns>One for each problem that it names.</returns>
    private static IReadOnlyList<Vulnerability> CreateVulnerabilities(V1.Vulnerability vulnerability)
    {
        List<string> names = [.. vulnerability.Numbers.Prepend(vulnerability.Number).Distinct(StringComparer.OrdinalIgnoreCase)];

        return [.. Vulnerability.ChooseIds(names).Select(id => new Vulnerability
        {
            Id = id,
            Name = vulnerability.Number,
            Names = names,
            Source = vulnerability.Source,
            Title = vulnerability.Title,
            Description = vulnerability.Description,
            Severity = vulnerability.Severity == V1.Severity.Unspecified ? null : vulnerability.Severity.ToString(),
            Score = vulnerability.HasScore ? vulnerability.Score : null,
            IsExploited = vulnerability.HasIsExploited ? vulnerability.IsExploited : null,
            // A value that makes no sense is no value
            Likelihood = vulnerability.HasLikelihood && (vulnerability.Likelihood is >= 0 and <= 1) ? vulnerability.Likelihood : null,
        })];
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Container} did not answer completely: {Code}. {Reason}")]
    private partial void LogFailure(string container, StatusCode code, string reason);
}
