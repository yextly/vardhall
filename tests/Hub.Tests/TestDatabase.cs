using System.Diagnostics;
using Npgsql;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>An empty PostgreSQL database for one test.</summary>
internal sealed class TestDatabase : IAsyncDisposable
{
    private const string Variable = "VARDHALL_TEST_DATABASE";

    private readonly string _server;
    private readonly string _name;

    private TestDatabase(string server, string name)
    {
        (_server, _name) = (server, name);
        // On a busy computer the usual 15 and 30 seconds can be too short, and then the host answers that the accounts cannot be read. The client of the tests waits 100
        ConnectionString = new NpgsqlConnectionStringBuilder(server) { Database = name, Pooling = false, Timeout = 60, CommandTimeout = 90 }.ConnectionString;
    }

    public string ConnectionString { get; }

    public static async Task<TestDatabase> CreateAsync()
    {
        var server = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrWhiteSpace(server))
        {
            // On a build server, a skipped test would look like a good one
            Assert.False(Environment.GetEnvironmentVariable("CI") == "true", $"{Variable} is not set.");
            Assert.Skip($"Set {Variable} to the connection string of a PostgreSQL server where databases can be created");
        }

        var name = $"vardhall_test_{Guid.NewGuid():N}";
        await RunAsync(server!, $"CREATE DATABASE {name}").ConfigureAwait(false);
        return new TestDatabase(server!, name);
    }

    public async Task<T> ReadAsync<T>(string query)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
#pragma warning disable CA2100
        await using var command = new NpgsqlCommand(query, connection);
#pragma warning restore CA2100
        return (T)(await command.ExecuteScalarAsync().ConfigureAwait(false))!;
    }

    /// <summary>Keeps others from using a table until the end of the test, or until it is disposed.</summary>
    public async Task<IAsyncDisposable> LockAsync(string table)
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await connection.BeginTransactionAsync().ConfigureAwait(false);
#pragma warning disable CA2100
        await using var command = new NpgsqlCommand($"LOCK TABLE {table} IN ACCESS EXCLUSIVE MODE", connection);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        return connection;
    }

    /// <summary>Waits until so many connections wait for a lock.</summary>
    public async Task WaitForLocksAsync(int count)
    {
        var limit = Stopwatch.StartNew();
        while (await ReadAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'").ConfigureAwait(false) < count)
        {
            Assert.True(limit.Elapsed < TimeSpan.FromSeconds(30), $"Fewer than {count} connections wait.");
            await Task.Delay(50, TestContext.Current.CancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync() => await RunAsync(_server, $"DROP DATABASE IF EXISTS {_name} WITH (FORCE)").ConfigureAwait(false);

    private static async Task RunAsync(string server, string text)
    {
        await using var connection = new NpgsqlConnection(server);
        await connection.OpenAsync().ConfigureAwait(false);
#pragma warning disable CA2100
        await using var command = new NpgsqlCommand(text, connection);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }
}
