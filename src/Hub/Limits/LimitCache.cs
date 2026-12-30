using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;

namespace Yextly.Vardhall.Hub.Limits;

/// <summary>Keeps the limits in memory, and reads them again after a change.</summary>
internal sealed partial class LimitCache(IServiceScopeFactory scopes, SignInSettings settings, TimeProvider clock, ILogger<LimitCache> logger)
{
    /// <summary>Then they are read again. A change that lost its connection can be done later than anybody knows, and another copy of Vardhall can make one too.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);

    private readonly Lock _lock = new();
    private (InstanceLimits Limits, DateTimeOffset ReadAt, long Reading)? _current;
    private DateTimeOffset? _warnedAt;
    private string? _reported;
    private long _readings;
    private int _changes;

    /// <summary>Fails when they are not known and the database does not answer. The defaults can differ from what the administrators chose, so they never take their place.</summary>
    public async ValueTask<InstanceLimits> GetAsync(CancellationToken cancellationToken)
    {
        // Without a sign-in there is no database, and nobody who could change them
        if (!settings.IsOn)
        {
            return InstanceLimits.Default;
        }

        var now = clock.GetUtcNow();
        long reading;
        int changes;
        lock (_lock)
        {
            if (_current is { } known && (now >= known.ReadAt) && (now - known.ReadAt < Lifetime))
            {
                return known.Limits;
            }

            (reading, changes) = (++_readings, _changes);
        }

        InstanceLimits limits;
        try
        {
            limits = await ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (SignInSetup.IsFromDatabase(ex) && !cancellationToken.IsCancellationRequested && KeepLast(ex) is { } last)
        {
            return last;
        }

        lock (_lock)
        {
            // What was read before a change must not stay
            if (changes != _changes)
            {
                return _current?.Limits ?? limits;
            }

            // A slow older reading must not replace a newer one
            if (_current is { } newer && (newer.Reading > reading))
            {
                return newer.Limits;
            }

            (_current, _warnedAt) = ((limits, now, reading), null);
            if (_reported == limits.Version)
            {
                return limits;
            }

            _reported = limits.Version;
        }

        Report(limits);
        return limits;
    }

    /// <summary>Has to be called after every attempt to change them, because one that failed at the very end can have worked.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _current = null;
            _changes++;
        }
    }

    /// <summary>The last ones that are known are better than none. Null when there are none.</summary>
    private InstanceLimits? KeepLast(Exception exception)
    {
        InstanceLimits? last;
        lock (_lock)
        {
            var now = clock.GetUtcNow();
            last = _current?.Limits;
            if ((last == null) || (_warnedAt is { } warned && (now >= warned) && (now - warned < Lifetime)))
            {
                return last;
            }

            _warnedAt = now;
        }

        LogKept(exception);
        return last;
    }

    private async Task<InstanceLimits> ReadAsync(CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var database = scope.ServiceProvider.GetRequiredService<VardhallDbContext>();
            return InstanceLimits.Create(await database.Limits.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false));
        }
    }

    private void Report(InstanceLimits limits)
    {
        foreach (var limit in limits.All)
        {
            if (limit.IsIgnored)
            {
                if (limits.FindConflict(limit.Name) is { } group)
                {
                    LogConflict(limit.Name, group.Name, limit.Default);
                }
                else
                {
                    LogIgnored(limit.Name, limit.Default);
                }
            }
            else if (limit.Value != limit.Default)
            {
                LogChanged(limit.Name, limit.Value, limit.Default);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The limits cannot be read again, so the last ones that are known still count.")]
    private partial void LogKept(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "The limit {Name} is {Value:0.##}. Its default is {Default:0.##}.")]
    private partial void LogChanged(string name, decimal value, decimal @default);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The stored value of the limit {Name} is not accepted by this version of Vardhall, so its default of {Default:0.##} counts.")]
    private partial void LogIgnored(string name, decimal @default);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The stored value of the limit {Name} does not count, because {Group} do not fit together, so its default of {Default:0.##} counts.")]
    private partial void LogConflict(string name, string group, decimal @default);
}
