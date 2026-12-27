using System.IO.Compression;
using Yextly.Vardhall.Collector.Uploads;
using Yextly.Vardhall.Hub.Reading;

namespace Yextly.Vardhall.Hub.Commands;

/// <summary>Reads an SBOM that somebody sent, and passes it on to the plugin that knows the builds.</summary>
internal sealed class SbomReceiver(HubReader reader, IHostApplicationLifetime lifetime) : IDisposable
{
    // An SBOM needs several times its size in memory while it is checked, so the others wait
    private const int MaximumAtOnce = 2;

    // Each one keeps its compressed SBOM in memory, 30 MB at most
    private const int MaximumWaiting = 12;

    private static readonly TimeSpan _maximumReading = TimeSpan.FromMinutes(2);

    private readonly SemaphoreSlim _places = new(MaximumAtOnce);
    private int _waiting;

    /// <returns>The id to ask for the end of the import, or why the SBOM is refused.</returns>
    public async Task<(Guid? Id, string Refusal)> ReceiveAsync(HttpRequest request, string name, string version, bool isLatest, string? line, CancellationToken cancellationToken)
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
            return await PassOnAsync(received, isCompressed, name, version, isLatest, line, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _waiting);
        }
    }

    public void Dispose() => _places.Dispose();

    private async Task<(Guid? Id, string Refusal)> PassOnAsync(byte[] received, bool isCompressed, string name, string version, bool isLatest, string? line, CancellationToken cancellationToken)
    {
        await _places.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // The command checked it too, but anybody with a key can send something else
            var upload = SbomUpload.Create(isCompressed ? Decompress(received) : received, name, version, isLatest, line);
            var source = await reader.GetInventoryAsync(cancellationToken).ConfigureAwait(false);
            // Not with the token of the request. The SBOM can be stored although the sender is gone, and then nobody would know who sent it
            cancellationToken.ThrowIfCancellationRequested();
            return await source.Container.UploadAsync(source.Plugin, upload, lifetime.ApplicationStopping).ConfigureAwait(false);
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
}
