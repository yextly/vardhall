using System.Security.Claims;
using Yextly.Vardhall.Hub.Decisions;
using Yextly.Vardhall.Hub.Expiry;
using Yextly.Vardhall.Hub.FalseAlarms;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Rules;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Hub.Views;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub;

/// <summary>What the pages ask. It only reads.</summary>
internal static class Api
{
    private const int MaximumItems = 1000;
    private const int MaximumQuery = 200;

    // The page is complete without the files
    private static readonly TimeSpan _filesWait = TimeSpan.FromSeconds(5);

    public static void Map(RouteGroupBuilder group, SignInSettings settings)
    {
        // Before the others, so no address can forget it
        group.AddEndpointFilter(async (context, next) => Hide(await HandleAsync(context, next).ConfigureAwait(false), context.HttpContext.User, settings));

        var risks = group.MapGroup("").RequireAuthorization(Permissions.RisksRead);
        var inventory = group.MapGroup("").RequireAuthorization(Permissions.InventoryRead);
        var ruleGroup = group.MapGroup("").RequireAuthorization(Permissions.RulesRead);
        var pluginGroup = group.MapGroup("").RequireAuthorization(Permissions.PluginsRead);

        risks.MapGet("/overview", (DecisionReader reader, CancellationToken token) => AnswerAsync(reader, OverviewView.Create, token));
        risks.MapGet("/vulnerabilities", (DecisionReader reader, FindingUse? use, Severity[] severity, bool? decided, bool? falseAlarms, bool? covered, bool? setAside, bool? wouldSetAside, bool? lookAgain, bool? urgent, string? environment, string? component, bool? byComponent, int? take, CancellationToken token) =>
            AnswerAsync(reader, x => FindingViews.GetList(x, use, severity, lookAgain == true ? FindingGroup.Decided : falseAlarms == true ? FindingGroup.FalseAlarm : decided == true ? FindingGroup.Decided : covered == true ? FindingGroup.Covered : setAside == true ? FindingGroup.SetAside : wouldSetAside == true ? FindingGroup.WouldSetAside : FindingGroup.Open, urgent == true, lookAgain == true, environment, component, byComponent == true, Math.Clamp(take ?? 50, 1, MaximumItems)), token));
        risks.MapGet("/vulnerability", (DecisionReader reader, string vulnerability, string component, CancellationToken token) =>
            FindAsync(reader, x => FindingViews.GetDetailAsync(reader, x, vulnerability, component, token), token));
        inventory.MapGet("/products", (DecisionReader reader, CancellationToken token) => AnswerAsync(reader, ProductView.Create, token));
        inventory.MapGet("/builds/{id:guid}", async (DecisionReader decisions, HubReader reader, SupportReader support, ExceptionReader exceptions, RequestLimits limits, TimeProvider clock, Guid id, CancellationToken token) =>
        {
            var snapshot = await decisions.GetAsync(token).ConfigureAwait(false);
            var (build, problems) = await BuildView.CreateAsync(reader, support, await limits.GetAsync(token).ConfigureAwait(false), clock, await exceptions.GetActiveAsync(token).ConfigureAwait(false), snapshot, id, token).ConfigureAwait(false);
            return build == null ? FailNotFound(snapshot.Problems) : Results.Ok(CreateAnswer(snapshot, build, problems));
        });
        inventory.MapGet("/vms", async (DecisionReader reader, SupportReader support, RequestLimits limits, CancellationToken token) =>
        {
            var snapshot = await reader.GetAsync(token).ConfigureAwait(false);
            var (vms, problems) = await ReadVmsAsync(snapshot, support, await limits.GetAsync(token).ConfigureAwait(false), null, token).ConfigureAwait(false);
            return Results.Ok(CreateAnswer(snapshot, vms, problems));
        });
        inventory.MapGet("/environments", (DecisionReader reader, CancellationToken token) => AnswerAsync(reader, EnvironmentView.GetList, token));
        inventory.MapGet("/environment", async (DecisionReader reader, SupportReader support, RequestLimits limits, string name, CancellationToken token) =>
        {
            var snapshot = await reader.GetAsync(token).ConfigureAwait(false);
            if (EnvironmentView.GetDetail(snapshot, name) is not { } environment)
            {
                return FailNotFound(snapshot.Problems);
            }

            var (vms, problems) = environment.Vms.Count == 0 ? ([], []) : await ReadVmsAsync(snapshot, support, await limits.GetAsync(token).ConfigureAwait(false), environment.Name, token).ConfigureAwait(false);
            return Results.Ok(CreateAnswer(snapshot, environment with { Vms = vms }, problems));
        });
        risks.MapGet("/expiry", async (HubReader reader, IExpiryStore expiry, TimeProvider clock, CancellationToken token) =>
        {
            var snapshot = await reader.GetAsync(token).ConfigureAwait(false);
            // The mode as it is now, because whoever changed it looks at once
            var record = await expiry.GetAsync(token).ConfigureAwait(false);
            return Results.Ok(CreateAnswer(snapshot, ExpiryView.Create(snapshot, ExpiryPlan.Create(snapshot, record, snapshot.Limits, clock.GetUtcNow()))));
        });
        inventory.MapGet("/search", SearchAsync);
        risks.MapGet("/support", async (HubReader reader, SupportReader support, ExceptionReader exceptions, RequestLimits limits, FindingUse? use, SupportState? state, bool? toFix, bool? tolerated, int? take, CancellationToken token) =>
        {
            var snapshot = await reader.GetAsync(token).ConfigureAwait(false);
            var report = await support.GetAsync(snapshot, await limits.GetAsync(token).ConfigureAwait(false), token).ConfigureAwait(false);
            var active = await exceptions.GetActiveAsync(token).ConfigureAwait(false);
            return Results.Ok(CreateAnswer(snapshot, SupportViews.GetList(snapshot, report, active, use, state, toFix == true, tolerated == true, Math.Clamp(take ?? 50, 1, MaximumItems)), report.Problems));
        });
        risks.MapGet("/exceptions", async (HubReader reader, SupportReader support, ExceptionReader exceptions, RequestLimits limits, CancellationToken token) =>
        {
            var snapshot = await reader.GetAsync(token).ConfigureAwait(false);
            var report = await support.GetAsync(snapshot, await limits.GetAsync(token).ConfigureAwait(false), token).ConfigureAwait(false);
            var all = await exceptions.GetHistoryAsync(null, null, token).ConfigureAwait(false);
            return Results.Ok(CreateAnswer(snapshot, AddNeed(snapshot, report, all, await exceptions.GetActiveAsync(token).ConfigureAwait(false)), report.Problems));
        });
        risks.MapGet("/platforms", async (HubReader reader, TimeProvider clock, CancellationToken token) =>
        {
            var (platforms, problems) = await reader.GetPlatformsAsync(token).ConfigureAwait(false);
            return Results.Ok(new Answer<IReadOnlyList<PlatformLink>> { ReadAt = clock.GetUtcNow(), Problems = [.. problems.Select(x => x.Text)], Content = platforms });
        });
        risks.MapGet("/platforms/{id}", async (HubReader reader, SupportReader support, RequestLimits limits, string id, FindingUse? use, CancellationToken token) =>
        {
            var snapshot = await reader.GetAsync(token).ConfigureAwait(false);
            var (platforms, problems) = await reader.GetPlatformsAsync(token).ConfigureAwait(false);
            if (platforms.FirstOrDefault(x => x.Id == id) is not { } platform)
            {
                return FailNotFound(problems, "No plugin for this platform is connected.");
            }

            var report = await support.GetAsync(snapshot, await limits.GetAsync(token).ConfigureAwait(false), token).ConfigureAwait(false);
            return Results.Ok(CreateAnswer(snapshot, PlatformViews.GetList(snapshot, report, platform, use, support.FindLowestRelease(id, snapshot)), report.GetProblems(id)));
        });
        risks.MapGet("/support-line", async (HubReader reader, SupportReader support, ExceptionReader exceptions, RequestLimits limits, string product, string? line, string? version, CancellationToken token) =>
        {
            var snapshot = await reader.GetAsync(token).ConfigureAwait(false);
            var report = await support.GetAsync(snapshot, await limits.GetAsync(token).ConfigureAwait(false), token).ConfigureAwait(false);
            if (SupportViews.GetDetail(snapshot, report, new SupportKey(product, line, line == null ? version ?? "" : null)) is not { } detail)
            {
                return FailNotFound(snapshot.Problems.Concat(report.Problems));
            }

            // As in the list: what is supported needs no exception, also when it had one before the maker changed the date
            var isTolerable = detail.Summary.State is SupportState.Ended or SupportState.EndsSoon;
            List<SupportException> active = line == null ? [] : [.. (await exceptions.GetActiveAsync(token).ConfigureAwait(false)).Where(x => (x.Product == product) && (x.Line == line))];
            var covers = isTolerable ? SupportViews.FindCovers(snapshot, report, active) : [];
            // The same environment can have a build that is covered and one that is not
            List<string> tolerated = covers.Count == 0 ? [] : [.. detail.Usage.Select(x => x.Environment).Where(x => covers.All(c => !snapshot.IsUsedIn(c.Project, x) || c.Cover.Places.Contains(x)))];
            detail = detail with
            {
                Files = await FindFilesAsync(reader, snapshot, detail, token).ConfigureAwait(false),
                Exceptions = line == null ? [] : AddNeed(snapshot, report, await exceptions.GetHistoryAsync(product, line, token).ConfigureAwait(false), active),
                ToleratedIn = tolerated,
                NotEnoughIn = isTolerable ? [.. detail.Usage.Select(x => x.Environment).Where(x => active.Exists(e => ExceptionRules.Includes(e, x))).Except(tolerated)] : [],
            };
            return Results.Ok(CreateAnswer(snapshot, detail, report.Problems));
        });
        ruleGroup.MapGet("/false-alarm-checks", (DecisionReader reader, FalseAlarmReader falseAlarms, CancellationToken token) => AnswerAsync(reader, x => FalseAlarmView.Create(x, falseAlarms.Settings), token));
        ruleGroup.MapGet("/rules", async (DecisionReader reader, CancellationToken token) =>
        {
            var rules = await reader.GetRulesAsync(token).ConfigureAwait(false);
            return await AnswerAsync(reader, x => RuleView.Create(x, rules), token).ConfigureAwait(false);
        });
        ruleGroup.MapGet("/rules/own", async (DecisionReader reader, RuleDirectory directory, CancellationToken token) =>
        {
            var reading = await reader.GetForRulesAsync(token).ConfigureAwait(false);
            return Results.Ok(CreateAnswer(reading.Snapshot, OwnRuleView.Create(reading, directory)));
        });
        pluginGroup.MapGet("/plugins", async (HubReader reader, ClaimsPrincipal user, TimeProvider clock, CancellationToken token) =>
        {
            var plugins = await reader.GetPluginsAsync(token).ConfigureAwait(false);
            var shown = Access.MaySeeCauses(user, settings) ? plugins : [.. plugins.Select(x => x with { Reason = null, IsReasonHidden = x.Reason != null, Failures = [], IsAnswerMissing = false, IsAnswerRefused = false, Container = null, Id = null })];
            return Results.Ok(new Answer<IReadOnlyList<PluginStatus>> { ReadAt = clock.GetUtcNow(), Problems = [], Content = shown });
        });

        // Otherwise a wrong address would answer with the start page
        group.Map("/{**rest}", () => SignInApi.Fail(StatusCodes.Status404NotFound, "There is no such address.")).RequireAuthorization(Access.Reader);
    }

    // The page has more to show than the operating systems, so it waits only a short time
    private static async Task<(IReadOnlyList<VmSummary> Vms, IReadOnlyList<Problem> Problems)> ReadVmsAsync(Snapshot snapshot, SupportReader support, InstanceLimits limits, string? environment, CancellationToken token)
    {
        var report = await support.GetAsync(snapshot.WithoutDecisions, limits, SupportReader.ShortWait, token).ConfigureAwait(false);
        var vms = VmView.GetList(snapshot, report, environment);
        var shown = vms.Select(x => x.Build.Id).OfType<Guid>().ToHashSet();
        return (vms, shown.Count == 0 ? [] : [.. report.DateProblems, .. report.DescribeUnread(snapshot, shown)]);
    }

    private static IReadOnlyList<ExceptionInfo> AddNeed(Snapshot snapshot, SupportReport report, IReadOnlyList<ExceptionInfo> exceptions, IReadOnlyList<SupportException> active)
    {
        if (exceptions.Count == 0)
        {
            return exceptions;
        }

        var lines = SupportViews.GetLines(snapshot, report);
        var newest = SupportViews.GetLinesOfNewest(snapshot, report);
        var environments = SupportViews.GetEnvironments(snapshot, report);
        var counting = SupportViews.FindCovers(snapshot, report, active).Where(x => x.Cover.Places.Count > 0).SelectMany(x => x.Cover.Exceptions).Select(x => x.Id).ToHashSet();
        var isComplete = report.IsKnown && snapshot.IsComplete && (snapshot.Problems.Count == 0) && report.IsCertain;
        // A failed upload leaves the newest build of a product without content
        var isNewestKnown = !snapshot.Projects.Any(x => snapshot.IsNewest(x) && !x.IsBundle && !Snapshot.HasSbom(x));
        // What runs there without an SBOM can have the product too
        List<string> notChecked = [.. MissingBuilds.Find(snapshot).SelectMany(x => x.Environments)];
        return [.. exceptions.Select(x => x with { HasPage = lines.Contains((x.Product, x.Line)), IsNeeded = IsNeeded(x), IsWithoutEffect = IsWithoutEffect(x) })];

        // Something it names runs the product, and an environment without an exception has the VM too
        bool IsWithoutEffect(ExceptionInfo exception) =>
            (exception.State == ExceptionState.Active) && !counting.Contains(exception.Id) && environments[(exception.Product, exception.Line)].Any(x => Includes(exception, x));

        // Found is a proof, also in an incomplete reading. Not found is one only in a complete one
        bool? IsNeeded(ExceptionInfo exception) =>
            exception.State != ExceptionState.Active ? null
            : counting.Contains(exception.Id) || (exception.IsEverywhere && newest.Contains((exception.Product, exception.Line))) ? true
            : isComplete && (isNewestKnown || !exception.IsEverywhere) && !notChecked.Exists(x => Includes(exception, x)) ? false
            : null;
    }

    private static bool Includes(ExceptionInfo exception, string environment) => exception.IsEverywhere || exception.Environments.Contains(environment, StringComparer.OrdinalIgnoreCase);

    private static async Task<IResult> SearchAsync(HubReader reader, string? q, CancellationToken token)
    {
        var query = q?.Trim() ?? "";
        if (query.Length is < SearchView.MinimumLength or > MaximumQuery)
        {
            return SignInApi.Fail(StatusCodes.Status400BadRequest, $"Type {SearchView.MinimumLength} to {MaximumQuery} characters.");
        }

        var snapshot = await reader.GetAsync(token).ConfigureAwait(false);
        try
        {
            var (result, problems) = await SearchView.CreateAsync(reader, snapshot, query, token).ConfigureAwait(false);
            return Results.Ok(CreateAnswer(snapshot, result, problems));
        }
        catch (SearchBusyException ex)
        {
            return SignInApi.Fail(StatusCodes.Status503ServiceUnavailable, ex.Message);
        }
    }

    private static async Task<IResult> AnswerAsync<T>(DecisionReader reader, Func<Snapshot, T> create, CancellationToken token)
    {
        var snapshot = await reader.GetAsync(token).ConfigureAwait(false);
        return Results.Ok(CreateAnswer(snapshot, create(snapshot)));
    }

    private static async Task<IResult> FindAsync<T>(DecisionReader reader, Func<Snapshot, Task<T?>> find, CancellationToken token)
        where T : class
    {
        var snapshot = await reader.GetAsync(token).ConfigureAwait(false);
        return await find(snapshot).ConfigureAwait(false) is { } content
            ? Results.Ok(CreateAnswer(snapshot, content))
            : FailNotFound(snapshot.Problems);
    }

    // Something that could not be read must not look like something that is not there
    private static IResult FailNotFound(IEnumerable<Problem> problems, string text = "The hub had no such entry when it was read.")
    {
        List<Problem> all = [.. problems];
        var reason = string.Join(' ', all.Select(x => x.Text).Distinct().Prepend(text));
        return SignInApi.Fail(StatusCodes.Status404NotFound, reason, GetDetails(all));
    }

    private static IReadOnlyList<string> GetDetails(IEnumerable<Problem> problems) => [.. problems.Select(x => x.Detail).OfType<string>().Distinct()];

    private static Answer<T> CreateAnswer<T>(Snapshot snapshot, T content, IEnumerable<Problem>? problems = null)
    {
        List<Problem> all = [.. snapshot.Problems, .. problems ?? []];
        return new() { ReadAt = snapshot.ReadAt, Problems = [.. all.Select(x => x.Text).Distinct()], Details = GetDetails(all), Content = content };
    }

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
            return FailUnavailable(ex);
        }
    }

    /// <summary>With the cause, which only an administrator may get.</summary>
    public static IResult FailUnavailable(PluginFailureException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return SignInApi.Fail(StatusCodes.Status503ServiceUnavailable, "The data could not be read. Try again in a moment, and tell an administrator when that does not help.", [exception.Message]);
    }

    /// <summary>Removes the causes for everybody who is no administrator.</summary>
    public static object? Hide(object? result, ClaimsPrincipal user, SignInSettings settings) =>
        !Access.MaySeeCauses(user, settings) && (result is IValueHttpResult { Value: IExplained answer })
            ? Results.Json(answer.WithoutCauses(), answer.GetType(), ApiJsonContext.Default, statusCode: (result as IStatusCodeHttpResult)?.StatusCode)
            : result;

    private static async Task<IReadOnlyList<ContainingFile>?> FindFilesAsync(HubReader reader, Snapshot snapshot, SupportDetail detail, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        stop.CancelAfter(_filesWait);
        try
        {
            return await SupportViews.FindFilesAsync(reader, snapshot, detail, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }
}
