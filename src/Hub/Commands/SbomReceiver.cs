using System.IO.Compression;
using Yextly.Vardhall.Collector;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Uploads;
using Yextly.Vardhall.Hub.Expiry;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.SignIn;

namespace Yextly.Vardhall.Hub.Commands;

/// <summary>Reads an SBOM that somebody sent, and passes it on to the plugin that knows the builds.</summary>
internal sealed class SbomReceiver(HubReader reader, IContainerContents contents, VmUploads vms, IPlaceStore links, IExpiryStore expiry, LimitCache limits, TimeProvider clock, IHostApplicationLifetime lifetime) : IDisposable
{
    // An SBOM needs several times its size in memory while it is checked, so the others wait
    private const int MaximumAtOnce = 2;

    // Each one keeps its compressed SBOM in memory, 30 MB at most
    private const int MaximumWaiting = 12;

    private static readonly TimeSpan _maximumReading = TimeSpan.FromMinutes(2);

    /// <summary>How long an answer can wait for what the bundles say. Tests make it shorter.</summary>
    public TimeSpan MaximumComparing { get; set; } = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _places = new(MaximumAtOnce);
    private int _waiting;

    /// <returns>With the id to ask for the end of the import, or why the SBOM is refused. And what the sender should know, or null.</returns>
    public async Task<(SbomUpload Upload, Guid? Id, string Refusal, string? Note)> ReceiveAsync(HttpRequest request, string name, string version, bool isLatest, string? line, IReadOnlyList<string> applications, CancellationToken cancellationToken)
    {
        try
        {
            if (Interlocked.Increment(ref _waiting) > MaximumWaiting)
            {
                throw new PluginFailureException("Vardhall gets too many SBOMs at the same time. Try again in a moment.", canPassByItself: true);
            }

            var isCompressed = IsCompressed(request);
            // Without a place, because a slow sender would keep it from the others
            var received = await ReadInTimeAsync(request, cancellationToken).ConfigureAwait(false);
            return await PassOnAsync(received, isCompressed, name, version, isLatest, line, applications, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _waiting);
        }
    }

    public void Dispose() => _places.Dispose();

    /// <summary>Waits until no SBOM is passed on. The next ones wait until the result is disposed.</summary>
    /// <remarks>Only one caller at a time, because two could each wait for what the other one has.</remarks>
    public async Task<IDisposable> WaitForUploadsAsync(CancellationToken cancellationToken)
    {
        var turn = new Turn(_places);
        try
        {
            for (var i = 0; i < MaximumAtOnce; i++)
            {
                await _places.WaitAsync(cancellationToken).ConfigureAwait(false);
                turn.Count++;
            }

            return turn;
        }
        catch
        {
            turn.Dispose();
            throw;
        }
    }

    /// <summary>From now on, the build counts for some time by itself. The hub has the SBOM already, so this does not use the token of the request.</summary>
    /// <returns>Its path, and until when. Null for one that stays: the latest and a cluster.</returns>
    /// <exception cref="PluginFailureException">It could not be kept, so the sender has to repeat all of it.</exception>
    public async Task<(string Path, DateTimeOffset? Until)> StartTimeAsync(SbomUpload upload, string who)
    {
        ArgumentNullException.ThrowIfNull(upload);

        var build = CreateTarget(upload);
        if (build.Kind == ItemKind.Cluster)
        {
            return (build.Path, null);
        }

        try
        {
            var until = clock.GetUtcNow() + (await limits.GetAsync(lifetime.ApplicationStopping).ConfigureAwait(false)).Expiry;
            var times = await expiry.RenewAsync([build], [], until, [], who, lifetime.ApplicationStopping).ConfigureAwait(false);
            return (build.Path, upload.IsLatest ? null : times[0].EndsAt);
        }
        catch (Exception ex) when (SignInSetup.IsFromDatabase(ex) || (ex is UnknownOutcomeException))
        {
            throw new PluginFailureException("The SBOM was accepted, but the time that it counts could not be kept, because the database of Vardhall did not answer. Upload it again.", canPassByItself: true);
        }
    }

    /// <summary>Keeps what a container says about itself. The hub has the SBOM already, so this does not use the token of the request.</summary>
    /// <returns>Where a bundle says something different.</returns>
    /// <exception cref="PluginFailureException">It could not be kept, so the sender has to repeat all of it.</exception>
    public async Task<IReadOnlyList<string>> KeepContentsAsync(SbomUpload upload)
    {
        ArgumentNullException.ThrowIfNull(upload);

        if (upload.Contents.Count == 0)
        {
            return [];
        }

        if (upload.Type != SbomUpload.Container)
        {
            try
            {
                return ContentNotes.CreateForBundle(upload, await contents.GetAsync(lifetime.ApplicationStopping).ConfigureAwait(false));
            }
            catch (Exception ex) when (SignInSetup.IsFromDatabase(ex))
            {
                return ["Whether a container says something different about its applications is not known. The database of Vardhall did not answer."];
            }
        }

        var content = upload.Contents[0];
        try
        {
            await contents.SaveAsync(content, lifetime.ApplicationStopping).ConfigureAwait(false);
        }
        catch (Exception ex) when (SignInSetup.IsFromDatabase(ex))
        {
            throw new PluginFailureException("The SBOM was accepted, but the applications inside could not be kept, because the database of Vardhall did not answer. Upload it again.", canPassByItself: true);
        }

        // It only compares, and a proxy would end a long wait as if the upload had failed
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
        limit.CancelAfter(MaximumComparing);
        try
        {
            var source = await reader.GetInventoryAsync(limit.Token).ConfigureAwait(false);
            var (_, bundles) = await source.Container.ReadCurrentBuildsAsync(source.Plugin, limit.Token).ConfigureAwait(false);
            return ContentNotes.CreateForContainer(content, bundles);
        }
        catch (Exception ex) when (ex is PluginFailureException or OperationCanceledException)
        {
            return [$"Whether a bundle says something different about the applications is not known. {(ex is PluginFailureException ? ex.Message : "Reading the bundles takes too long.")}"];
        }
    }

    private static LinkTarget CreateTarget(SbomUpload upload) =>
        new(upload.Type switch { SbomUpload.Bundle => ItemKind.Bundle, SbomUpload.Container => ItemKind.Container, SbomUpload.Cluster => ItemKind.Cluster, SbomUpload.Vm => ItemKind.Vm, _ => ItemKind.Application }, upload.Name, upload.Version);

    /// <exception cref="CollectionException">Somebody ended this version, and it is still there.</exception>
    private async Task CheckNotRetiredAsync(SbomUpload upload, CancellationToken cancellationToken)
    {
        var build = CreateTarget(upload);
        var times = (await expiry.GetAsync(cancellationToken).ConfigureAwait(false)).Builds;
        // A device from before has another version, and maybe another kind
        if (build.Kind == ItemKind.Vm ? !times.Values.Any(x => (x.RetiredAt != null) && (x.Build.Key.Key.Name == build.Key.Key.Name)) : times.GetValueOrDefault(build.Key)?.RetiredAt == null)
        {
            return;
        }

        var snapshot = await reader.ReadCurrentBuildsAsync(cancellationToken).ConfigureAwait(false);
        if (build.Kind == ItemKind.Vm ? snapshot.Usage.FindVm(build) is { } vm && snapshot.IsRetired(vm) : snapshot.Projects.Any(x => ExpiryRecord.CreateTarget(x).Key == build.Key))
        {
            throw new CollectionException($"This {(build.Kind == ItemKind.Vm ? "VM" : "version")} is retired, so it is not uploaded. Take that back first with \"vardhall retire --undo {build.Path}\".");
        }

        // Dependency-Track deleted it, and the worker has not seen that yet
        await expiry.TakeBackAsync([build], null, AuditLog.System, cancellationToken).ConfigureAwait(false);
    }

    // What the database says. A VM can have a link before its first SBOM
    private async Task<bool> IsVmAsync(string name, CancellationToken cancellationToken) =>
        await vms.IsKnownAsync(name, cancellationToken).ConfigureAwait(false)
        || (await links.GetAsync(cancellationToken).ConfigureAwait(false) ?? []).Any(x => ((x.Kind == ItemKind.Vm) && (x.Name == name)) || x.Links.Any(l => (l.Target.Kind == ItemKind.Vm) && (EnvironmentTags.Normalize(l.Target.Name) == name)));

    private async Task<(SbomUpload Upload, Guid? Id, string Refusal, string? Note)> PassOnAsync(byte[] received, bool isCompressed, string name, string version, bool isLatest, string? line, IReadOnlyList<string> applications, CancellationToken cancellationToken)
    {
        await _places.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // The command checked it too, but anybody with a key can send something else
            var upload = SbomUpload.Create(isCompressed ? Decompress(received) : received, name, version, isLatest, line, applications);
            var source = await reader.GetInventoryAsync(cancellationToken).ConfigureAwait(false);
            await CheckNotRetiredAsync(upload, cancellationToken).ConfigureAwait(false);
            // Reading all builds can fail, and without a VM no cluster needs it
            if ((upload.Type == SbomUpload.Vm) || ((upload.Type == SbomUpload.Cluster) && await IsVmAsync(EnvironmentTags.Normalize(upload.Name), cancellationToken).ConfigureAwait(false)))
            {
                PlaceNames.Check(await reader.ReadCurrentBuildsAsync(cancellationToken).ConfigureAwait(false), CreateTarget(upload).Kind, EnvironmentTags.Normalize(upload.Name));
            }

            cancellationToken.ThrowIfCancellationRequested();
            // Not with the token of the request. The SBOM can be stored although the sender is gone, and then nobody would know who sent it
            Task<(Guid? Id, string Refusal)> SendAsync() => source.Container.UploadAsync(source.Plugin, upload, lifetime.ApplicationStopping);
            if (upload.Type == SbomUpload.Vm)
            {
                var (sent, reason, note) = await vms.SendAsync(upload, SendAsync, cancellationToken).ConfigureAwait(false);
                return (upload, sent, reason, note);
            }

            var (id, refusal) = await SendAsync().ConfigureAwait(false);
            return (upload, id, refusal, null);
        }
        finally
        {
            _places.Release();
        }
    }

    private static async Task<byte[]> ReadInTimeAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_maximumReading);
        try
        {
            using var content = new MemoryStream();
            await request.Body.CopyToAsync(content, limit.Token).ConfigureAwait(false);
            return content.ToArray();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new BadHttpRequestException("The SBOM did not arrive in time.", StatusCodes.Status408RequestTimeout);
        }
    }

    private static bool IsCompressed(HttpRequest request) => request.Headers.ContentEncoding.ToString() switch
    {
        "" => false,
        "gzip" => true,
        _ => throw new BadHttpRequestException("An SBOM can only be compressed with gzip.", StatusCodes.Status415UnsupportedMediaType),
    };

    private static byte[] Decompress(byte[] received)
    {
        using var gzip = new GZipStream(new MemoryStream(received), CompressionMode.Decompress);
        using var content = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        try
        {
            // Counted while it is read, because a small file can become a very large one
            while ((count = gzip.Read(buffer)) > 0)
            {
                if (content.Length + count > SbomUpload.MaximumSize)
                {
                    throw new BadHttpRequestException(SbomUpload.TooLarge, StatusCodes.Status413PayloadTooLarge);
                }

                content.Write(buffer, 0, count);
            }
        }
        catch (InvalidDataException)
        {
            throw new BadHttpRequestException("The SBOM cannot be decompressed.");
        }

        return content.ToArray();
    }

    private sealed class Turn(SemaphoreSlim places) : IDisposable
    {
        public int Count { get; set; }

        public void Dispose()
        {
            if (Count > 0)
            {
                places.Release(Count);
                Count = 0;
            }
        }
    }
}
