using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Yextly.Vardhall.Collector;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Views;

namespace Yextly.Vardhall.Hub.Commands;

/// <summary>What "vardhall upload", "vardhall mark", "vardhall ls" and "vardhall affected" ask.</summary>
internal static class CommandApi
{
    private const int MaximumNumber = 200;

    // In seconds. Many proxies give up after 60
    private const int MaximumWait = 30;

    private static readonly TimeSpan _checkInterval = TimeSpan.FromSeconds(2);

    public static void Map(RouteGroupBuilder api)
    {
        var group = api.MapGroup("/v1").AddEndpointFilter(HandleAsync);

        group.MapPost("/uploads", UploadAsync).RequireAuthorization(Access.Upload);
        group.MapGet("/uploads/{id:guid}", GetUploadAsync).RequireAuthorization(Access.Upload);
        group.MapPost("/marks", MarkAsync).RequireAuthorization(Access.Mark);
        group.MapGet("/items", ListAsync);
        group.MapGet("/affected", FindAffectedAsync);
    }

    private static async Task<IResult> UploadAsync(SbomReceiver receiver, HttpRequest request, string? name, string? version, bool? latest, string? line, [FromQuery] string[]? contains, CancellationToken token)
    {
        var (upload, id, refusal) = await receiver.ReceiveAsync(request, name ?? "", version ?? "", latest == true, line, contains ?? [], token).ConfigureAwait(false);
        if (id is not { } accepted)
        {
            return SignInApi.Fail(StatusCodes.Status422UnprocessableEntity, refusal);
        }

        // At once, because the hub has the SBOM whatever happens next
        await RecordAsync(request.HttpContext, "Sent an SBOM", $"{name?.Trim()}:{version?.Trim()}", contains is { Length: > 0 } ? string.Join('\n', contains) : null).ConfigureAwait(false);
        var receipt = new UploadReceipt { Id = accepted, Notes = await receiver.KeepContentsAsync(upload).ConfigureAwait(false) };
        return Results.Json(receipt, VardhallJsonContext.Default.UploadReceipt, statusCode: StatusCodes.Status202Accepted);
    }

    /// <param name="reader">Knows the plugin with the builds.</param>
    /// <param name="lifetime">Ends the wait when the hub stops.</param>
    /// <param name="id">The id that the upload got.</param>
    /// <param name="wait">For how many seconds the answer can wait for the end of the import. Null for not at all.</param>
    /// <param name="token">Stops the request.</param>
    private static async Task<IResult> GetUploadAsync(HubReader reader, IHostApplicationLifetime lifetime, Guid id, int? wait, CancellationToken token)
    {
        if (wait is < 0 or > MaximumWait)
        {
            return SignInApi.Fail(StatusCodes.Status400BadRequest, $"The wait has to be 0 to {MaximumWait} seconds.");
        }

        var maximum = TimeSpan.FromSeconds(wait ?? 0);
        var watch = Stopwatch.StartNew();
        var source = await reader.GetInventoryAsync(token).ConfigureAwait(false);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.ApplicationStopping);
        while (true)
        {
            var state = await source.Container.GetUploadStateAsync(source.Plugin, id, token).ConfigureAwait(false);
            if (state == ImportState.Unknown)
            {
                return SignInApi.Fail(StatusCodes.Status404NotFound, "There is no upload with this id, or it ended too long ago.");
            }

            var left = maximum - watch.Elapsed;
            if ((state != ImportState.Running) || (left <= TimeSpan.Zero) || stop.IsCancellationRequested)
            {
                return Results.Json(new UploadProgress { State = state }, VardhallJsonContext.Default.UploadProgress);
            }

            await Task.Delay(left < _checkInterval ? left : _checkInterval, stop.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static async Task<IResult> MarkAsync(BuildMarker marker, HttpRequest request, CancellationToken token)
    {
        if (!request.HasJsonContentType())
        {
            return SignInApi.Fail(StatusCodes.Status415UnsupportedMediaType, "The environments have to be JSON.");
        }

        var content = await request.ReadFromJsonAsync(VardhallJsonContext.Default.MarkRequest, token).ConfigureAwait(false) ?? throw new CollectionException("There is no environment.");
        content.Check();
        var result = await marker.MarkAsync(content, token).ConfigureAwait(false);
        // Most of them change nothing, because they run every night
        if (!content.IsDryRun && (result.Planned > 0))
        {
            var environments = content.Environments.Select(x => x.Name.Trim()).Concat(content.Removed.Select(x => $"{x.Trim()} (removed)"));
            await RecordAsync(request.HttpContext, $"Marked builds in use, {result.Changes.Count} of {result.Planned} changed", string.Join(", ", environments)).ConfigureAwait(false);
        }

        return Results.Json(result, VardhallJsonContext.Default.MarkResult);
    }

    // Without a sign-in there is no audit log, and no key either
    private static Task RecordAsync(HttpContext context, string action, string subject, string? after = null) =>
        context.RequestServices.GetService<AuditLog>()?.SaveAsync(context.User, action, subject, after) ?? Task.CompletedTask;

    private static async Task<IResult> ListAsync(HubReader reader, string? path, bool? holders, CancellationToken token)
    {
        var item = ItemPath.Parse(path ?? "");
        var (list, reason) = new ItemView(await reader.ReadCurrentBuildsAsync(token).ConfigureAwait(false)).Find(item, holders == true);
        return list == null ? SignInApi.Fail(StatusCodes.Status404NotFound, reason) : Results.Json(list, VardhallJsonContext.Default.ItemList);
    }

    private static async Task<IResult> FindAffectedAsync(HubReader reader, string? number, CancellationToken token)
    {
        number = number?.Trim() ?? "";
        return number.Length is 0 or > MaximumNumber
            ? SignInApi.Fail(StatusCodes.Status400BadRequest, $"The number of the vulnerability needs 1 to {MaximumNumber} characters.")
            : Results.Json(await AffectedView.CreateAsync(reader, number, token).ConfigureAwait(false), VardhallJsonContext.Default.AffectedResult);
    }

    private static async ValueTask<object?> HandleAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context).ConfigureAwait(false);
        }
        catch (PluginFailureException ex)
        {
            // The command tries again only when that can help
            return SignInApi.Fail(ex.CanPassByItself ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status424FailedDependency, ex.Message);
        }
        catch (CollectionException ex)
        {
            return SignInApi.Fail(StatusCodes.Status400BadRequest, ex.Message);
        }
        catch (JsonException)
        {
            return SignInApi.Fail(StatusCodes.Status400BadRequest, "The request has not the expected content. Do the command and Vardhall have the same version?");
        }
        catch (BadHttpRequestException ex)
        {
            return SignInApi.Fail(ex.StatusCode, ex.Message);
        }
    }
}
