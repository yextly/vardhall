using Microsoft.Extensions.Configuration;
using Yextly.Vardhall.Hub.Rules;

namespace Yextly.Vardhall.Hub.Tests;

public sealed class RuleDirectoryTests
{
    [Fact]
    public void WithoutAnOptionThereIsNoDirectory()
    {
        var directory = Read();

        Assert.Equal((null, null), (directory.Path, directory.FindFile("rules.json")));
    }

    [Theory]
    [InlineData(" ", true, "needs a directory")]
    [InlineData("rules", false, "needs a sign-in")]
    public void OptionsThatCannotWorkStopTheStart(string path, bool hasDatabase, string expected) =>
        Assert.Contains(expected, Assert.Throws<WebHostException>(() => Read(path, hasDatabase)).Message, StringComparison.Ordinal);

    /// <summary>A volume can hang for good. Then nothing fails, and the rules are old.</summary>
    [Fact]
    public void ReadingThatDoesNotEndIsAFailure()
    {
        var directory = Read("rules");
        var now = DateTimeOffset.UnixEpoch;

        directory.Start(now);
        Assert.Null(directory.FindFailure(now + TimeSpan.FromMinutes(2)));
        Assert.Contains("does not end", directory.FindFailure(now + TimeSpan.FromMinutes(3)), StringComparison.Ordinal);

        directory.End(null);
        Assert.Null(directory.FindFailure(now + TimeSpan.FromMinutes(3)));
    }

    private static RuleDirectory Read(string? path = null, bool hasDatabase = true) =>
        RuleDirectory.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [RuleDirectory.PathOption] = path }).Build(), hasDatabase);
}
