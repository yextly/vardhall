using System.Data.Common;
using Yextly.Vardhall.Hub.Limits;

namespace Yextly.Vardhall.Hub.SignIn;

/// <summary>Stops the start with a reason, instead of failing at the first sign-in.</summary>
internal sealed class InstallationCheck(IServiceScopeFactory scopes, LimitCache limits) : IHostedLifecycleService
{
    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            string? problem;
            try
            {
                problem = await scope.ServiceProvider.GetRequiredService<InstallationService>().CheckAsync(cancellationToken).ConfigureAwait(false);
                if (problem == null)
                {
                    // Now, so the log says at every start which limits are not the default
                    await limits.GetAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is DbException or InvalidOperationException)
            {
                throw new WebHostException($"The database of the accounts cannot be read. Check {SignInSettings.DatabaseVariable}, and that the database runs.", ex);
            }

            if (problem != null)
            {
                throw new WebHostException(problem);
            }
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
