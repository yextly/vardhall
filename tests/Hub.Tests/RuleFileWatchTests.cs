using System.Data.Common;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yextly.Vardhall.Hub.Rules;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What nobody sees otherwise: failures, files that change, and reading that does not end.</summary>
public sealed class RuleFileWatchTests : ILogger<RuleFileWatch>, IDisposable
{
    private readonly RuleDirectory _directory = new("rules");
    private readonly ManualTime _time = new();
    private readonly List<string> _lines = [];
    private readonly ServiceProvider _services;
    private readonly RuleFileWatch _watch;
    private Func<RuleFileService> _create = () => throw new NotSupportedException();

    public RuleFileWatchTests()
    {
        _services = new ServiceCollection().AddScoped(_ => _create()).BuildServiceProvider();
        _watch = new RuleFileWatch(_services.GetRequiredService<IServiceScopeFactory>(), _directory, _time, this);
    }

    public void Dispose()
    {
        _watch.Dispose();
        _services.Dispose();
    }

    [Fact]
    public async Task EveryCauseIsInTheLogOnceAndOnlyTheDatabaseIsCalledTheDatabase()
    {
        await FailAsync(new InvalidOperationException("first"));
        Assert.Contains("unexpected", _directory.FindFailure(_time.Now), StringComparison.Ordinal);
        await FailAsync(new InvalidOperationException("first"));
        await FailAsync(new InvalidOperationException("second"));
        await FailAsync(new DbUpdateException("third", new InventedDatabaseException()));
        Assert.Contains("database", _directory.FindFailure(_time.Now), StringComparison.Ordinal);
        Assert.Equal(["first", "second", "third"], _lines);
    }

    [Fact]
    public async Task ReadingThatDoesNotEndIsReportedWhileItRuns()
    {
        string? failure = null;
        await RunAsync(() =>
        {
            failure = _directory.FindFailure(_time.Now + TimeSpan.FromMinutes(3));
            throw new RuleFileException("other");
        });

        Assert.Contains("does not end", failure, StringComparison.Ordinal);
        Assert.Equal("other", _directory.FindFailure(_time.Now + TimeSpan.FromMinutes(3)));
    }

    /// <summary>A part of the old files with a part of the new ones is something that nobody wrote.</summary>
    [Theory]
    [InlineData("a a", "a", 2)]
    [InlineData("a b b", "b", 3)]
    [InlineData("a b c d", null, 4)]
    public async Task FilesAreUsedWhenTheyAreTheSameTwoTimesInARow(string contents, string? expected, int reads)
    {
        var left = new Queue<string>(contents.Split(' '));

        var files = await RuleFileReader.ReadTwiceAsync(() => Task.FromResult<List<(string, byte[])>>([("rules.json", Encoding.UTF8.GetBytes(left.Dequeue()))]));

        Assert.Equal(expected, files == null ? null : Encoding.UTF8.GetString(files[0].Content));
        Assert.Equal(contents.Split(' ').Length - reads, left.Count);
    }

    IDisposable? ILogger.BeginScope<TState>(TState state) => null;

    bool ILogger.IsEnabled(LogLevel logLevel) => true;

    void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => _lines.Add(exception!.Message);

    private Task FailAsync(Exception exception) => RunAsync(() => throw exception);

    private Task RunAsync(Func<RuleFileService> create)
    {
        _create = create;
        return _watch.RunOnceAsync(TestContext.Current.CancellationToken);
    }

    private sealed class InventedDatabaseException : DbException;
}
