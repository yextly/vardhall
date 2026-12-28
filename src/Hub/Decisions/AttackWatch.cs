namespace Yextly.Vardhall.Hub.Decisions;

/// <summary>Looks every hour whether attackers use something that somebody decided about, also when nobody opens a page.</summary>
internal sealed partial class AttackWatch(IServiceScopeFactory scopes, ILogger<AttackWatch> logger) : BackgroundService
{
    private static readonly TimeSpan _interval = TimeSpan.FromHours(1);

    // Not at once, because the plugins often start together with this
    private static readonly TimeSpan _firstWait = TimeSpan.FromMinutes(5);

    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            await scope.ServiceProvider.GetRequiredService<DecisionReader>().KeepAttacksAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_firstWait);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            timer.Period = _interval;
            try
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            // An error that leaves this method would stop the whole hub
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                LogFailure(ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The hourly look for attacks on what somebody decided about did not finish. It is tried again in an hour.")]
    private partial void LogFailure(Exception exception);
}
