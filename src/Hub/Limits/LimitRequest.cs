using System.Text.Json;

namespace Yextly.Vardhall.Hub.Limits;

/// <summary>What a page sent to change limits, before anything of it was checked.</summary>
internal sealed record LimitRequest
{
    public required string Version { get; init; }

    /// <summary>Any value, so the refusal can name the limit and its range.</summary>
    public required Dictionary<string, JsonElement> Limits { get; init; }

    /// <returns>Null when the request says something that nobody knows, or says it twice.</returns>
    public static async Task<LimitRequest?> ReadAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return await JsonSerializer.DeserializeAsync(request.Body, LimitJsonContext.Default.LimitRequest, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
