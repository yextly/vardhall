using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Google.Protobuf.WellKnownTypes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Plugins;

/// <param name="Items">All that the source has.</param>
/// <param name="ConfirmedAt">When the source last said that these are current.</param>
/// <param name="ValidFor">How long the source is not asked again.</param>
/// <param name="Problem">Why they are not newer, for people. Null when they are current.</param>
/// <param name="Failure">The cause of the problem. Null when they are current.</param>
public sealed record DailyAnswer<T>(IReadOnlyList<T> Items, DateTimeOffset ConfirmedAt, TimeSpan ValidFor, string? Problem, SourceFailure? Failure)
{
    public Validity CreateValidity() => new() { ConfirmedAt = ConfirmedAt.ToTimestamp(), ValidFor = ValidFor.ToDuration() };

    /// <param name="subject">Such as "This list is".</param>
    /// <returns>Null when there is no problem.</returns>
    public string? DescribeProblem(string subject) => Problem == null ? null : $"{Problem} {subject} from {ConfirmedAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.";
}

/// <summary>What all the daily sources have in common.</summary>
public static class DailySource
{
    // The largest file has about 14 MB
    private const int MaximumBytes = 64 * 1024 * 1024;

    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(1);

    /// <summary>Vardhall can ask again after seconds when something failed. The source must not notice that.</summary>
    public static readonly TimeSpan PauseAfterFailure = TimeSpan.FromMinutes(15);

    /// <param name="services">Gets the source.</param>
    /// <param name="name">For people.</param>
    /// <param name="option">The option of the user for another address.</param>
    /// <param name="address">Where the file is when the user says nothing.</param>
    /// <param name="read">Reads the file. It fails with a <see cref="FormatException"/> when something in it cannot be used.</param>
    public static IServiceCollection AddDailySource<T>(this IServiceCollection services, string name, string option, string address, Func<byte[], IReadOnlyList<T>> read)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(_ => CreateHandler());
        return services.AddSingleton(x => new DailySource<T>(
            name,
            ReadAddress(option, x.GetRequiredService<IConfiguration>()[option], address),
            read,
            CreateClient(x.GetRequiredService<HttpMessageHandler>(), TimeSpan.FromMinutes(1)),
            x.GetRequiredService<TimeProvider>(),
            x.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DailySource).FullName!)));
    }

    public static HttpMessageHandler CreateHandler() => new SocketsHttpHandler
    {
        // It reaches only the address that somebody chose
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(10),
    };

    /// <param name="handler">Stays open, because all the sources of a container share it.</param>
    /// <param name="timeout">For the whole file.</param>
    public static HttpClient CreateClient(HttpMessageHandler handler, TimeSpan timeout)
    {
        var client = new HttpClient(handler, disposeHandler: false) { Timeout = timeout, MaxResponseContentBufferSize = MaximumBytes };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Vardhall");
        return client;
    }

    /// <exception cref="PluginException">It is no address of a file.</exception>
    public static Uri ReadAddress(string option, string? text, string example) =>
        Uri.TryCreate(text ?? example, UriKind.Absolute, out var address) && (address.Scheme is "https" or "http") && (address.UserInfo.Length == 0)
            ? address
            : throw new PluginException($"--{option} needs the whole address, such as {example}.");
}

/// <summary>Asks the source once a day whether something changed, and keeps the last good answer when that fails.</summary>
/// <param name="name">For people.</param>
/// <param name="address">The file to read.</param>
/// <param name="read">Reads the file. It fails when something in it cannot be used.</param>
/// <param name="client">For this source only.</param>
/// <param name="clock">What the day is counted with.</param>
/// <param name="logger">The log.</param>
public sealed class DailySource<T>(string name, Uri address, Func<byte[], IReadOnlyList<T>> read, HttpClient client, TimeProvider clock, ILogger logger) : IDisposable
{
    private readonly SemaphoreSlim _lock = new(1);
    private Download? _last;
    private (string Reason, DateTimeOffset Time, SourceFailure Cause)? _failure;

    /// <exception cref="PluginException">The source was never read.</exception>
    public async Task<DailyAnswer<T>> GetAsync(CancellationToken cancellationToken)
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
                ? new DailyAnswer<T>(_last.Items, _last.ConfirmedAt, GetNextTime() - clock.GetUtcNow(), _failure?.Reason, _failure?.Cause)
                : throw new PluginException(_failure!.Value.Reason, canPassByItself: true) { Failure = _failure.Value.Cause };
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
        _failure is { } failure ? failure.Time + DailySource.PauseAfterFailure
        : _last != null ? _last.ConfirmedAt + DailySource.Lifetime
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
            Log.NotUpdated(logger, name, ex.InnerException == null ? LogText.GetMessage(ex) : $"{LogText.GetMessage(ex)} {LogText.GetMessage(ex.InnerException)}");
            var now = clock.GetUtcNow();
            var cause = SourceFailures.Create(name, ex, (ex as HttpRequestException)?.StatusCode, now, now + DailySource.PauseAfterFailure);
            _failure = (ex is FormatException ? $"The answer of {name} could not be used." : $"{name} did not answer as expected.", now, cause);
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
            Log.NotChanged(logger, name);
            return _last with { ConfirmedAt = clock.GetUtcNow() };
        }

        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new HttpRequestException($"The answer was {(int)response.StatusCode}.", null, response.StatusCode);
        }

        var items = read(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
        Log.Downloaded(logger, name, items.Count);
        return new Download(items, response.Headers.ETag, clock.GetUtcNow());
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
            throw new HttpRequestException(HttpRequestError.InvalidResponse, "The answer could not be unpacked.", ex);
        }
    }

    /// <param name="Items">What the file says.</param>
    /// <param name="Tag">The version tag. Null when the source gave none.</param>
    /// <param name="ConfirmedAt">When it was downloaded, or found unchanged.</param>
    private sealed record Download(IReadOnlyList<T> Items, EntityTagHeaderValue? Tag, DateTimeOffset ConfirmedAt);
}
