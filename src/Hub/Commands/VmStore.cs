using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;

namespace Yextly.Vardhall.Hub.Commands;

/// <summary>Remembers the last SBOM of each VM. All names are in small letters.</summary>
internal interface IVmStore
{
    /// <returns>Keeps other uploads for this VM out until it is disposed. Null when one is there already.</returns>
    Task<IAsyncDisposable?> TryLockAsync(string name, CancellationToken cancellationToken);

    Task<StoredVm?> FindAsync(string name, CancellationToken cancellationToken);

    Task<IReadOnlyList<StoredVm>> GetAllAsync(CancellationToken cancellationToken);

    Task SaveAsync(StoredVm vm, CancellationToken cancellationToken);

    Task RemoveAsync(string name, CancellationToken cancellationToken);
}

/// <summary>For a test installation, which has no database.</summary>
internal sealed class MemoryVmStore : IVmStore
{
    private readonly ConcurrentDictionary<string, bool> _locked = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, StoredVm> _vms = new(StringComparer.Ordinal);

    public Task<IAsyncDisposable?> TryLockAsync(string name, CancellationToken cancellationToken) => Task.FromResult<IAsyncDisposable?>(_locked.TryAdd(name, true) ? new Turn(_locked, name) : null);

    public Task<StoredVm?> FindAsync(string name, CancellationToken cancellationToken) => Task.FromResult(_vms.GetValueOrDefault(name));

    public Task<IReadOnlyList<StoredVm>> GetAllAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<StoredVm>>([.. _vms.Values]);

    public Task SaveAsync(StoredVm vm, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(vm);

        _vms[vm.Name] = vm;
        return Task.CompletedTask;
    }

    public Task RemoveAsync(string name, CancellationToken cancellationToken)
    {
        _vms.TryRemove(name, out _);
        return Task.CompletedTask;
    }

    private sealed class Turn(ConcurrentDictionary<string, bool> locked, string name) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            locked.TryRemove(name, out _);
            return ValueTask.CompletedTask;
        }
    }
}

internal sealed class DatabaseVmStore(IServiceScopeFactory scopes) : IVmStore
{
    public async Task<IAsyncDisposable?> TryLockAsync(string name, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        try
        {
            var database = scope.ServiceProvider.GetRequiredService<VardhallDbContext>();
            if (await database.TryLockVmAsync(name, cancellationToken).ConfigureAwait(false))
            {
                return new Turn(scope, database, name);
            }
        }
        catch
        {
            await scope.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        await scope.DisposeAsync().ConfigureAwait(false);
        return null;
    }

    public Task<StoredVm?> FindAsync(string name, CancellationToken cancellationToken) =>
        UseAsync(x => x.Vms.AsNoTracking().SingleOrDefaultAsync(v => v.Name == name, cancellationToken));

    public Task<IReadOnlyList<StoredVm>> GetAllAsync(CancellationToken cancellationToken) =>
        UseAsync<IReadOnlyList<StoredVm>>(async x => await x.Vms.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false));

    public Task SaveAsync(StoredVm vm, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(vm);

        return UseAsync(x => x.KeepVmAsync(vm, cancellationToken));
    }

    public Task RemoveAsync(string name, CancellationToken cancellationToken) =>
        UseAsync(x => x.Vms.Where(v => v.Name == name).ExecuteDeleteAsync(cancellationToken));

    private async Task<T> UseAsync<T>(Func<VardhallDbContext, Task<T>> action)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            return await action(scope.ServiceProvider.GetRequiredService<VardhallDbContext>()).ConfigureAwait(false);
        }
    }

    private sealed class Turn(AsyncServiceScope scope, VardhallDbContext database, string name) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await database.UnlockVmAsync(name).ConfigureAwait(false);
            }
            catch (Exception ex) when (SignInSetup.IsFromDatabase(ex))
            {
                // PostgreSQL does it when the connection is gone
            }

            await scope.DisposeAsync().ConfigureAwait(false);
        }
    }
}
