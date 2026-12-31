using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Hub.Views;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Decisions;

/// <summary>Makes, reviews and ends exceptions for products without support.</summary>
internal sealed class ExceptionService(HubReader reader, SupportReader support, RequestLimits limits, VardhallDbContext database, AuditLog audit, TimeProvider clock)
{
    private const string Changed = "There is no such exception, or it does not count any more.";

    /// <returns>Why it was refused, and with which status. Null when it was not.</returns>
    public async Task<(int Status, string Reason)?> MakeAsync(ClaimsPrincipal actor, ExceptionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var (reference, responsible, measures) = (request.Reference?.Trim() ?? "", request.Responsible?.Trim() ?? "", request.Measures?.Trim() ?? "");
        List<string> environments = [.. (request.Environments ?? []).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
        var current = await limits.GetAsync(cancellationToken).ConfigureAwait(false);
        if (FindProblem(request, environments, reference, responsible, measures, today, current.ExceptionReviewMonths) is { } problem)
        {
            return (StatusCodes.Status400BadRequest, problem);
        }

        var snapshot = await reader.GetAsync(cancellationToken).ConfigureAwait(false);
        var report = await support.GetAsync(snapshot, current, cancellationToken).ConfigureAwait(false);
        if (SupportViews.GetDetail(snapshot, report, new SupportKey(request.Product ?? "", request.Line, null)) is not { } detail || (request.Line == null))
        {
            return (StatusCodes.Status404NotFound, "The hub had no such release line when it was read.");
        }

        if (detail.Summary.State is not (SupportState.Ended or SupportState.EndsSoon))
        {
            return (StatusCodes.Status400BadRequest, "Only something that has ended, or ends soon, needs an exception.");
        }

        // Only where it runs, so nobody makes one for the wrong environment by mistake
        if (environments.Find(x => !detail.Usage.Select(u => u.Environment).Concat(detail.VmsInside).Contains(x, StringComparer.OrdinalIgnoreCase)) is { } unknown)
        {
            return (StatusCodes.Status400BadRequest, $"The environment {unknown} does not run it.");
        }

        var exception = new SupportException
        {
            Id = Guid.CreateVersion7(),
            Product = request.Product!,
            Line = request.Line,
            Name = detail.Summary.Name,
            Environments = environments,
            IsEverywhere = request.IsEverywhere,
            Cause = request.Cause,
            Reference = reference.Length == 0 ? null : reference,
            Responsible = responsible,
            Measures = measures,
            RequiredUntil = request.RequiredUntil!.Value,
            ReviewOn = request.ReviewOn!.Value,
            MadeBy = actor.Identity!.Name!,
            MadeAt = now,
        };
        var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await database.LockDecisionsAsync(cancellationToken).ConfigureAwait(false);
            var others = await database.SupportExceptions.AsNoTracking().Where(x => (x.Product == request.Product) && (x.Line == request.Line) && (x.EndedAt == null)).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (others.Exists(x => (ExceptionRules.GetState(x, today) == ExceptionState.Active) && (x.IsEverywhere || environments.Exists(e => ExceptionRules.Includes(x, e)))))
            {
                return (StatusCodes.Status409Conflict, "There is already an exception for this. Review it, or end it first.");
            }

            database.SupportExceptions.Add(exception);
            audit.Add(actor, $"Made an exception, until {Write(ExceptionRules.GetLastDay(exception))}", Describe(exception));
            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
    }

    /// <summary>Keeps an exception until the next review. The old one stays readable.</summary>
    /// <returns>Why it was refused, and with which status. Null when it was not.</returns>
    public async Task<(int Status, string Reason)?> ReviewAsync(ClaimsPrincipal actor, Guid id, ExceptionReview review, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(review);

        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var note = review.Note?.Trim() ?? "";
        if ((FindProblem("What the review found", note, SupportException.MaximumText) ?? FindProblem(review.ReviewOn, today, (await limits.GetAsync(cancellationToken).ConfigureAwait(false)).ExceptionReviewMonths)) is { } problem)
        {
            return (StatusCodes.Status400BadRequest, problem);
        }

        var old = await database.SupportExceptions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken).ConfigureAwait(false);
        if ((old == null) || (ExceptionRules.GetState(old, today) != ExceptionState.Active))
        {
            return (StatusCodes.Status404NotFound, Changed);
        }

        var exception = new SupportException
        {
            Id = Guid.CreateVersion7(),
            Product = old.Product,
            Line = old.Line,
            Name = old.Name,
            Environments = old.Environments,
            IsEverywhere = old.IsEverywhere,
            Cause = old.Cause,
            Reference = old.Reference,
            Responsible = old.Responsible,
            Measures = old.Measures,
            RequiredUntil = old.RequiredUntil,
            ReviewOn = review.ReviewOn!.Value,
            Note = note,
            MadeBy = actor.Identity!.Name!,
            MadeAt = now,
        };
        return await EndAsync(actor, id, exception, cancellationToken).ConfigureAwait(false) ? null : (StatusCodes.Status404NotFound, Changed);
    }

    /// <returns>False when there is no such exception that still counts.</returns>
    public Task<bool> WithdrawAsync(ClaimsPrincipal actor, Guid id, CancellationToken cancellationToken) => EndAsync(actor, id, null, cancellationToken);

    private async Task<bool> EndAsync(ClaimsPrincipal actor, Guid id, SupportException? next, CancellationToken cancellationToken)
    {
        var transaction = await database.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            // The one who is first ends it, and the other one gets nothing
            var (name, now, replacedBy) = (actor.Identity!.Name!, clock.GetUtcNow(), next?.Id);
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            var count = await database.SupportExceptions
                .Where(x => (x.Id == id) && (x.EndedAt == null) && (x.RequiredUntil >= today) && (x.ReviewOn >= today))
                .ExecuteUpdateAsync(x => x.SetProperty(e => e.EndedBy, name).SetProperty(e => e.EndedAt, now).SetProperty(e => e.ReplacedBy, replacedBy), cancellationToken)
                .ConfigureAwait(false);
            if (count == 0)
            {
                return false;
            }

            if (next == null)
            {
                audit.Add(actor, "Ended an exception", Describe(await database.SupportExceptions.AsNoTracking().SingleAsync(x => x.Id == id, cancellationToken).ConfigureAwait(false)));
            }
            else
            {
                database.SupportExceptions.Add(next);
                audit.Add(actor, $"Reviewed an exception, until {Write(ExceptionRules.GetLastDay(next))}", Describe(next));
            }

            await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
    }

    private static string? FindProblem(ExceptionRequest request, List<string> environments, string reference, string responsible, string measures, DateOnly today, int months) =>
        !Enum.IsDefined(request.Cause) ? "Choose why it has to stay."
        : request.IsEverywhere == (environments.Count > 0) ? "Choose the environments, or everywhere."
        : FindProblem("The responsible person", responsible, SupportException.MaximumName)
            ?? FindProblem("What reduces the risk", measures, SupportException.MaximumText)
            ?? (reference.Length == 0 ? null : FindProblem("The reference", reference, SupportException.MaximumName))
            ?? (request.RequiredUntil is not { } end || (end < today) ? "Say until when it is required. The day cannot be in the past." : null)
            ?? FindProblem(request.ReviewOn, today, months);

    private static string? FindProblem(DateOnly? reviewOn, DateOnly today, int months) =>
        reviewOn is not { } day || (day < today) || (day > today.AddMonths(months)) ? $"The next review is needed, at most {Text.Months(months)} from now." : null;

    private static string? FindProblem(string name, string text, int maximum) =>
        text.Length is 0 || (text.Length > maximum) ? $"{name} needs 1 to {maximum} characters."
        // PostgreSQL does not take every character
        : text.Any(x => char.IsControl(x) && x is not ('\n' or '\r' or '\t')) ? $"{name} has a character that cannot be kept."
        : null;

    private static string Write(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Describe(SupportException exception) => $"{exception.Name}, {(exception.IsEverywhere ? "everywhere" : string.Join(", ", exception.Environments))}";
}
