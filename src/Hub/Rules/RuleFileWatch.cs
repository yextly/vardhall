using Yextly.Vardhall.Hub.SignIn;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>Looks at the directory with rules when Vardhall starts, and then every minute. Not every kind of volume tells when a file changes.</summary>
internal sealed partial class RuleFileWatch(IServiceScopeFactory scopes, RuleDirectory directory, TimeProvider clock, ILogger<RuleFileWatch> logger) : BackgroundService
{
    private static readonly TimeSpan _interval = TimeSpan.FromMinutes(1);

    private (Type Type, string Message)? _last;

    /// <summary>Never fails. The pages say what went wrong, and the rules stay as they are.</summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        directory.Start(clock.GetUtcNow());
        try
        {
            var scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                await scope.ServiceProvider.GetRequiredService<RuleFileService>().ApplyAsync(cancellationToken).ConfigureAwait(false);
            }

            directory.End(null);
            _last = null;
        }
        catch (RuleFileException ex)
        {
            Report(ex, ex.Message);
        }
        // An error that leaves this method would stop the whole hub
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            Report(ex, SignInSetup.IsFromDatabase(ex) ? "The database did not take them. The log has the cause." : "Something unexpected went wrong. The log has the cause.");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (directory.Path == null)
        {
            return;
        }

        using var timer = new PeriodicTimer(_interval);
        do
        {
            await RunOnceAsync(stoppingToken).ConfigureAwait(false);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    // Once, and not again every minute
    private void Report(Exception exception, string reason)
    {
        directory.End(reason);
        if (_last != (exception.GetType(), exception.Message))
        {
            _last = (exception.GetType(), exception.Message);
            LogFailure(exception, reason);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The rules were not read from their files, so they stay as they are: {Reason}")]
    private partial void LogFailure(Exception exception, string reason);
}
