using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Decisions;

/// <summary>Reads the exceptions as they are now.</summary>
internal sealed class ExceptionReader(TimeProvider clock, IServiceProvider services)
{
    // Without a sign-in there is no database, and nobody who could make one
    private readonly VardhallDbContext? _database = services.GetService<VardhallDbContext>();

    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<IReadOnlyList<SupportException>> GetActiveAsync(CancellationToken cancellationToken)
    {
        if (_database == null)
        {
            return [];
        }

        var today = Today;
        return await _database.SupportExceptions.AsNoTracking()
            .Where(x => (x.EndedAt == null) && (x.RequiredUntil >= today) && (x.ReviewOn >= today))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>The ended ones included. Those that count are first, then the newest.</summary>
    /// <param name="product">Null for all products.</param>
    /// <param name="line">Only together with a product.</param>
    /// <param name="cancellationToken">Ends the request.</param>
    public async Task<IReadOnlyList<ExceptionInfo>> GetHistoryAsync(string? product, string? line, CancellationToken cancellationToken)
    {
        if (_database == null)
        {
            return [];
        }

        var all = await _database.SupportExceptions.AsNoTracking()
            .Where(x => (product == null) || ((x.Product == product) && (x.Line == line)))
            .OrderByDescending(x => x.MadeAt)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. all.Select(x => Describe(x, Today)).OrderBy(x => x.State != ExceptionState.Active)];
    }

    private static ExceptionInfo Describe(SupportException exception, DateOnly today) => new()
    {
        Id = exception.Id,
        Product = exception.Product,
        Line = exception.Line,
        Name = exception.Name,
        Environments = exception.Environments,
        IsEverywhere = exception.IsEverywhere,
        Cause = exception.Cause,
        Reference = exception.Reference,
        Responsible = exception.Responsible,
        Measures = exception.Measures,
        RequiredUntil = exception.RequiredUntil,
        ReviewOn = exception.ReviewOn,
        Note = exception.Note,
        State = ExceptionRules.GetState(exception, today),
        MadeBy = exception.MadeBy,
        MadeAt = exception.MadeAt,
        EndedBy = exception.EndedBy,
        EndedAt = exception.EndedAt,
    };
}
