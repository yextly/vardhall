using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Views;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub;

/// <summary>What the pages ask. It only reads.</summary>
internal static class Api
{
    private const int MaximumItems = 1000;
    private const int MaximumQuery = 200;

    public static void Map(RouteGroupBuilder group)
    {
        group.AddEndpointFilter(HandleAsync);

        group.MapGet("/overview", (HubReader reader, CancellationToken token) => AnswerAsync(reader, OverviewView.Create, token));
        group.MapGet("/findings", (HubReader reader, FindingUse? use, bool? severe, string? environment, int? take, CancellationToken token) =>
            AnswerAsync(reader, x => FindingViews.GetList(x, use, severe == true, environment, Math.Clamp(take ?? 50, 1, MaximumItems)), token));
        group.MapGet("/finding", (HubReader reader, string vulnerability, string component, CancellationToken token) =>
            FindAsync(reader, x => Task.FromResult(FindingViews.GetDetail(x, vulnerability, component)), token));
        group.MapGet("/products", (HubReader reader, CancellationToken token) => AnswerAsync(reader, ProductView.Create, token));
        group.MapGet("/builds/{id:guid}", (HubReader reader, Guid id, CancellationToken token) => FindAsync(reader, x => BuildView.CreateAsync(reader, x, id, token), token));
        group.MapGet("/environments", (HubReader reader, CancellationToken token) => AnswerAsync(reader, EnvironmentView.GetList, token));
        group.MapGet("/environment", (HubReader reader, string name, CancellationToken token) => FindAsync(reader, x => Task.FromResult(EnvironmentView.GetDetail(x, name)), token));
        group.MapGet("/search", SearchAsync);
        group.MapGet("/plugins", async (HubReader reader, TimeProvider clock, CancellationToken token) =>
        {
            var plugins = await reader.GetPluginsAsync(token).ConfigureAwait(false);
            return Results.Ok(new Answer<IReadOnlyList<PluginStatus>> { ReadAt = clock.GetUtcNow(), Problems = [], Content = plugins });
        });

        // Otherwise a wrong address would answer with the start page
        group.Map("/{**rest}", () => SignInApi.Fail(StatusCodes.Status404NotFound, "There is no such address."));
    }

    private static async Task<IResult> SearchAsync(HubReader reader, string? q, CancellationToken token)
    {
        var query = q?.Trim() ?? "";
        if (query.Length is < SearchView.MinimumLength or > MaximumQuery)
        {
            return SignInApi.Fail(StatusCodes.Status400BadRequest, $"Type {SearchView.MinimumLength} to {MaximumQuery} characters.");
        }

        var snapshot = await reader.GetAsync(token).ConfigureAwait(false);
        var (result, problems) = await SearchView.CreateAsync(reader, snapshot, query, token).ConfigureAwait(false);
        return Results.Ok(CreateAnswer(snapshot, result) with { Problems = [.. snapshot.Problems, .. problems] });
    }

    private static async Task<IResult> AnswerAsync<T>(HubReader reader, Func<Snapshot, T> create, CancellationToken token)
    {
        var snapshot = await reader.GetAsync(token).ConfigureAwait(false);
        return Results.Ok(CreateAnswer(snapshot, create(snapshot)));
    }

    private static async Task<IResult> FindAsync<T>(HubReader reader, Func<Snapshot, Task<T?>> find, CancellationToken token)
        where T : class
    {
        var snapshot = await reader.GetAsync(token).ConfigureAwait(false);
        return await find(snapshot).ConfigureAwait(false) is { } content
            ? Results.Ok(CreateAnswer(snapshot, content))
            // Something that could not be read must not look like something that is not there
            : SignInApi.Fail(StatusCodes.Status404NotFound, string.Join(' ', snapshot.Problems.Prepend("The hub had no such entry when it was read.")));
    }

    private static Answer<T> CreateAnswer<T>(Snapshot snapshot, T content) => new() { ReadAt = snapshot.ReadAt, Problems = snapshot.Problems, Content = content };

    private static async ValueTask<object?> HandleAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        try
        {
            return await next(context).ConfigureAwait(false);
        }
        catch (PluginFailureException ex)
        {
            // Whoever asked the plugin wrote it to the log
            return SignInApi.Fail(StatusCodes.Status503ServiceUnavailable, ex.Message);
        }
    }
}
