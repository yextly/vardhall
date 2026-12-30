using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Yextly.Vardhall.Collector;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Uploads;
using Yextly.Vardhall.Hub.Expiry;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Views;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Commands;

/// <summary>What "vardhall upload", "vardhall link", "vardhall unlink", "vardhall renew", "vardhall ls" and "vardhall affected" ask.</summary>
internal static class CommandApi
{
    private const int MaximumNumber = 200;

    // In seconds. Many proxies give up after 60
    private const int MaximumWait = 30;

    private static readonly TimeSpan _checkInterval = TimeSpan.FromSeconds(2);

    public static void Map(RouteGroupBuilder api)
    {
        var group = api.MapGroup("/v1").AddEndpointFilter(HandleAsync);

        group.MapPost("/uploads", UploadAsync).RequireAuthorization(Permissions.SbomsUpload);
        group.MapGet("/uploads/{id:guid}", GetUploadAsync).RequireAuthorization(Permissions.SbomsUpload);
        group.MapPost("/links", (LinkService service, HttpRequest request, CancellationToken token) => LinkAsync(service, request, isLinking: true, token)).RequireAuthorization(Permissions.LinksWrite);
        group.MapPost("/links/remove", (LinkService service, HttpRequest request, CancellationToken token) => LinkAsync(service, request, isLinking: false, token)).RequireAuthorization(Permissions.LinksWrite);
        group.MapPost("/renewals", RenewAsync).RequireAuthorization(Permissions.LinksWrite);
        group.MapPost("/retirements", RetireAsync).RequireAuthorization(Permissions.BuildsRetire);
        group.MapGet("/items", ListAsync).RequireAuthorization(Permissions.InventoryRead);
        group.MapGet("/affected", FindAffectedAsync).RequireAuthorization(Permissions.RisksRead);
    }

    private static async Task<IResult> UploadAsync(SbomReceiver receiver, HttpRequest request, string? name, string? version, bool? latest, string? line, [FromQuery] string[]? contains, CancellationToken token)
    {
        var (upload, id, refusal, note) = await receiver.ReceiveAsync(request, name ?? "", version ?? "", latest == true, line, contains ?? [], token).ConfigureAwait(false);
        if (id is not { } accepted)
        {
            return SignInApi.Fail(StatusCodes.Status422UnprocessableEntity, refusal);
        }

        // At once, because the hub has the SBOM whatever happens next
        await RecordAsync(request.HttpContext, "Sent an SBOM", upload.Type == SbomUpload.Vm ? upload.ToString() : $"{name?.Trim()}:{version?.Trim()}", contains is { Length: > 0 } ? string.Join('\n', contains) : null).ConfigureAwait(false);
        var (path, until) = await receiver.StartTimeAsync(upload, AuditLog.GetActor(request.HttpContext.User)).ConfigureAwait(false);
        var receipt = new UploadReceipt { Id = accepted, Path = path, Until = until, Notes = [.. new[] { note }.OfType<string>(), .. await receiver.KeepContentsAsync(upload).ConfigureAwait(false)] };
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

    private static async Task<IResult> LinkAsync(LinkService service, HttpRequest request, bool isLinking, CancellationToken token)
    {
        if (!request.HasJsonContentType())
        {
            return SignInApi.Fail(StatusCodes.Status415UnsupportedMediaType, "What runs there has to be JSON.");
        }

        var content = await request.ReadFromJsonAsync(VardhallJsonContext.Default.LinkRequest, token).ConfigureAwait(false) ?? throw new CollectionException("There is no environment.");
        var result = await service.ChangeAsync(content, isLinking, AuditLog.GetActor(request.HttpContext.User), token).ConfigureAwait(false);
        return Results.Json(result, VardhallJsonContext.Default.LinkResult);
    }

    private static async Task<IResult> RenewAsync(RenewService service, HttpRequest request, CancellationToken token)
    {
        if (!request.HasJsonContentType())
        {
            return SignInApi.Fail(StatusCodes.Status415UnsupportedMediaType, "What to renew has to be JSON.");
        }

        var content = await request.ReadFromJsonAsync(VardhallJsonContext.Default.RenewRequest, token).ConfigureAwait(false) ?? throw new CollectionException("There is nothing to renew.");
        var result = await service.RenewAsync(content, AuditLog.GetActor(request.HttpContext.User), token).ConfigureAwait(false);
        return Results.Json(result, VardhallJsonContext.Default.RenewResult);
    }

    private static async Task<IResult> RetireAsync(RetireService service, HttpRequest request, CancellationToken token)
    {
        if (!request.HasJsonContentType())
        {
            return SignInApi.Fail(StatusCodes.Status415UnsupportedMediaType, "What to retire has to be JSON.");
        }

        var content = await request.ReadFromJsonAsync(VardhallJsonContext.Default.RetireRequest, token).ConfigureAwait(false) ?? throw new CollectionException("There is nothing to retire.");
        return Results.Json(await service.RetireAsync(content, AuditLog.GetActor(request.HttpContext.User), token).ConfigureAwait(false), VardhallJsonContext.Default.RetireResult);
    }

    // Without a sign-in there is no audit log, and no key either
    private static Task RecordAsync(HttpContext context, string action, string subject, string? after = null) =>
        context.RequestServices.GetService<AuditLog>()?.SaveAsync(context.User, action, subject, after) ?? Task.CompletedTask;

    private static async Task<IResult> ListAsync(HubReader reader, string? path, bool? holders, CancellationToken token)
    {
        var item = ItemPath.Parse(path ?? "");
        var snapshot = await reader.ReadCurrentBuildsAsync(token).ConfigureAwait(false);
        var (list, reason) = new ItemView(snapshot).Find(item, holders == true);
        return list == null ? SignInApi.Fail(StatusCodes.Status404NotFound, reason) : Results.Json(list with { Problems = [.. snapshot.Problems.Select(x => x.Text)] }, VardhallJsonContext.Default.ItemList);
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
        catch (UnknownOutcomeException ex)
        {
            Log.DatabaseFailed(context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(CommandApi)), ex);
            // The command says for this one that it may have been saved
            return SignInApi.Fail(StatusCodes.Status500InternalServerError, ex.Message);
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
