using System.Text.Json;
using Yextly.Vardhall.Collector;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Views;

namespace Yextly.Vardhall.Hub.Commands;

/// <summary>What "vardhall upload", "vardhall mark" and "vardhall affected" ask.</summary>
internal static class CommandApi
{
    private const int MaximumNumber = 200;

    public static void Map(RouteGroupBuilder api)
    {
        var group = api.MapGroup("").AddEndpointFilter(HandleAsync);

        group.MapPost("/uploads", UploadAsync).RequireAuthorization(Access.Upload);
        group.MapGet("/uploads/{id:guid}", async (HubReader reader, Guid id, CancellationToken token) =>
        {
            var source = await reader.GetInventoryAsync(token).ConfigureAwait(false);
            var state = await source.Container.GetUploadStateAsync(source.Plugin, id, token).ConfigureAwait(false);
            return Results.Json(new UploadProgress { State = state }, VardhallJsonContext.Default.UploadProgress);
        }).RequireAuthorization(Access.Upload);
        group.MapPost("/marks", MarkAsync).RequireAuthorization(Access.Mark);
        group.MapGet("/affected", FindAffectedAsync);
    }

    private static async Task<IResult> UploadAsync(SbomReceiver receiver, HttpRequest request, string? name, string? version, bool? latest, string? line, CancellationToken token)
    {
        var (id, refusal) = await receiver.ReceiveAsync(request, name ?? "", version ?? "", latest == true, line, token).ConfigureAwait(false);
        return id is { } accepted
            ? Results.Json(new UploadReceipt { Id = accepted }, VardhallJsonContext.Default.UploadReceipt, statusCode: StatusCodes.Status202Accepted)
            : SignInApi.Fail(StatusCodes.Status422UnprocessableEntity, refusal);
    }

    private static async Task<IResult> MarkAsync(BuildMarker marker, HttpRequest request, CancellationToken token)
    {
        if (!request.HasJsonContentType())
        {
            return SignInApi.Fail(StatusCodes.Status415UnsupportedMediaType, "The environments have to be JSON.");
        }

        var content = await request.ReadFromJsonAsync(VardhallJsonContext.Default.MarkRequest, token).ConfigureAwait(false) ?? throw new CollectionException("There is no environment.");
        content.Check();
        return Results.Json(await marker.MarkAsync(content, token).ConfigureAwait(false), VardhallJsonContext.Default.MarkResult);
    }

    private static async Task<IResult> FindAffectedAsync(HubReader reader, TimeProvider clock, string? number, CancellationToken token)
    {
        number = number?.Trim() ?? "";
        return number.Length is 0 or > MaximumNumber
            ? SignInApi.Fail(StatusCodes.Status400BadRequest, $"The number of the vulnerability needs 1 to {MaximumNumber} characters.")
            : Results.Json(await AffectedView.CreateAsync(reader, clock, number, token).ConfigureAwait(false), VardhallJsonContext.Default.AffectedResult);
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
