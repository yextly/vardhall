using System.Net;
using System.Net.Http.Headers;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.EndOfLifePlugin;

/// <param name="Products">All of them.</param>
/// <param name="ConfirmedAt">When the source last said that these are current.</param>
/// <param name="ValidFor">How long the source is not asked again.</param>
/// <param name="Problem">Why they are not newer, for people. Null when they are current.</param>
internal sealed record ProductAnswer(IReadOnlyList<LifecycleProduct> Products, DateTimeOffset ConfirmedAt, TimeSpan ValidFor, string? Problem);

/// <summary>Asks the source once a day whether something changed, and keeps the last good answer when that fails.</summary>
internal sealed class ProductSource(Uri address, HttpClient client, TimeProvider clock, ILogger<ProductSource> logger) : IDisposable
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(1);

    /// <summary>Vardhall can ask again after seconds when something failed. The source must not notice that.</summary>
    public static readonly TimeSpan PauseAfterFailure = TimeSpan.FromMinutes(15);

    private const string Name = "endoflife.date";

    private readonly SemaphoreSlim _lock = new(1);
    private Download? _last;
    private (string Reason, DateTimeOffset Time)? _failure;

    /// <exception cref="PluginException">The source was never read.</exception>
    public async Task<ProductAnswer> GetAsync(CancellationToken cancellationToken)
    {
        // Who asks at the same time waits for the same download
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (GetNextTime() <= clock.GetUtcNow())
            {
                await UpdateAsync(cancellationToken).ConfigureAwait(false);
            }

            return _last != null
                ? new ProductAnswer(_last.Products, _last.ConfirmedAt, GetNextTime() - clock.GetUtcNow(), _failure?.Reason)
                : throw new PluginException(_failure!.Value.Reason, canPassByItself: true);
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Dispose()
    {
        client.Dispose();
        _lock.Dispose();
    }

    private DateTimeOffset GetNextTime() =>
        _failure is { } failure ? failure.Time + PauseAfterFailure
        : _last != null ? _last.ConfirmedAt + Lifetime
        : DateTimeOffset.MinValue;

    private async Task UpdateAsync(CancellationToken cancellationToken)
    {
        try
        {
            _last = await DownloadAsync(cancellationToken).ConfigureAwait(false);
            _failure = null;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && (ex is HttpRequestException or OperationCanceledException or FormatException))
        {
            Log.NotUpdated(logger, ex.InnerException == null ? ex.Message : $"{ex.Message} {ex.InnerException.Message}");
            _failure = (ex is FormatException ? $"The answer of {Name} could not be used." : $"{Name} did not answer as expected.", clock.GetUtcNow());
        }
    }

    private async Task<Download> DownloadAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        if (_last?.Tag is { } tag)
        {
            request.Headers.IfNoneMatch.Add(tag);
        }

        using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        if ((response.StatusCode == HttpStatusCode.NotModified) && (_last != null))
        {
            Log.NotChanged(logger);
            return _last with { ConfirmedAt = clock.GetUtcNow() };
        }

        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new HttpRequestException($"The answer was {(int)response.StatusCode}.");
        }

        var products = ProductReader.Read(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
        Log.Downloaded(logger, products.Count);
        return new Download(products, response.Headers.ETag, clock.GetUtcNow());
    }

    // It reads the whole answer, so a damaged one fails here
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
        {
            throw new HttpRequestException("The answer could not be unpacked.", ex);
        }
    }

    /// <param name="Products">What the file says.</param>
    /// <param name="Tag">The version tag. Null when the source gave none.</param>
    /// <param name="ConfirmedAt">When it was downloaded, or found unchanged.</param>
    private sealed record Download(IReadOnlyList<LifecycleProduct> Products, EntityTagHeaderValue? Tag, DateTimeOffset ConfirmedAt);
}
