using System.Security;
using System.Text.Json;
using Yextly.Vardhall.Web.Client;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Rules;

/// <summary>Reads files with rules. One mistake refuses everything, because a part of the rules can hide what the others protect.</summary>
internal static class RuleFileReader
{
    /// <summary>In bytes, for one import and for all files of a directory.</summary>
    public const int MaximumSize = 10_000_000;

    private const int Attempts = 3;

    /// <summary>Reads every file of the directory that ends with .json. Not those that start with a dot, and not those in directories below it.</summary>
    /// <exception cref="RuleFileException">Something cannot be used. A directory without a file is one of these, because it looks like that while a volume is missing.</exception>
    public static async Task<IReadOnlyList<(string File, RuleInFile Rule)>> ReadDirectoryAsync(string directory, CancellationToken cancellationToken)
    {
        List<(string File, RuleInFile Rule)> rules = [];
        try
        {
            foreach (var (name, content) in await ReadFilesTwiceAsync(directory, cancellationToken).ConfigureAwait(false))
            {
                using var stream = new MemoryStream(content);
                rules.AddRange((await ReadAsync(stream, name, cancellationToken).ConfigureAwait(false)).Select(x => (name, x)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            throw new RuleFileException($"The directory {directory} cannot be read. {ex.Message}", ex);
        }

        // The name is how a rule is found again the next time
        return rules.GroupBy(x => x.Rule.Name, StringComparer.Ordinal).FirstOrDefault(x => x.Count() > 1) is { } twice
            ? throw new RuleFileException($"Two rules have the name \"{twice.Key}\", in {string.Join(" and ", twice.Select(x => x.File).Distinct(StringComparer.Ordinal))}.")
            : rules;
    }

    /// <param name="stream">The content.</param>
    /// <param name="name">Of the file, for the message.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <exception cref="RuleFileException">Something in it cannot be used.</exception>
    public static async Task<IReadOnlyList<RuleInFile>> ReadAsync(Stream stream, string name, CancellationToken cancellationToken)
    {
        RuleFile? file;
        try
        {
            file = await JsonSerializer.DeserializeAsync(stream, RuleJsonContext.Default.RuleFile, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw new RuleFileException($"{name} is no file with rules, or says something that this version of Vardhall does not know. {ex.Message}", ex);
        }

        if (file is not { Format: RuleFile.CurrentFormat } || file.Rules.Any(x => x is null))
        {
            throw new RuleFileException($"{name} is no file with rules that this version of Vardhall knows. The format has to be {RuleFile.CurrentFormat}.");
        }

        if (file.Rules.Count > RuleChecks.MaximumRules)
        {
            throw new RuleFileException($"{name} has {file.Rules.Count} rules. There can be {RuleChecks.MaximumRules}.");
        }

        List<RuleInFile> rules = [];
        foreach (var (rule, index) in file.Rules.Select((x, i) => (x, i)))
        {
            // The limit of the instance is not asked. When somebody lowers it, the hub would not start any more, and a saved file could not be added again. What is urgent stays open anyway.
            // One that has ended does nothing. Refusing it would stop all the others on the day after
            if (RuleChecks.Find(new OwnRuleRequest { Name = rule.Name, Reason = rule.Reason, Scope = rule.Rule }, DateOnly.MinValue, RuleChecks.HighestUrgentPercent) is [var problem, ..])
            {
                throw new RuleFileException($"Rule {index + 1} in {name} cannot be used. {problem.Reason}");
            }

            rules.Add(rule with { Name = rule.Name.Trim(), Reason = rule.Reason.Trim() });
        }

        return rules;
    }

    // Files can be exchanged while they are read. Half of the old ones with half of the new ones is something that nobody wrote
    private static async Task<List<(string Name, byte[] Content)>> ReadFilesTwiceAsync(string directory, CancellationToken cancellationToken)
    {
        return await ReadTwiceAsync(() => ReadFilesAsync(directory, cancellationToken)).ConfigureAwait(false) ?? throw new RuleFileException($"The files in {directory} change all the time.");
    }

    /// <returns>Null when it is never the same two times in a row.</returns>
    internal static async Task<List<(string Name, byte[] Content)>?> ReadTwiceAsync(Func<Task<List<(string Name, byte[] Content)>>> readAsync)
    {
        var files = await readAsync().ConfigureAwait(false);
        for (var i = 0; i < Attempts; i++)
        {
            var again = await readAsync().ConfigureAwait(false);
            if (files.Count == again.Count && files.Zip(again).All(x => (x.First.Name == x.Second.Name) && x.First.Content.AsSpan().SequenceEqual(x.Second.Content)))
            {
                return again;
            }

            files = again;
        }

        return null;
    }

    private static async Task<List<(string Name, byte[] Content)>> ReadFilesAsync(string directory, CancellationToken cancellationToken)
    {
        var entries = Directory.EnumerateFileSystemEntries(directory, "*.json").Where(x => !Path.GetFileName(x).StartsWith('.')).Order(StringComparer.Ordinal).ToList();
        if (entries.Count == 0)
        {
            throw new RuleFileException($"There is no file that ends with .json in {directory}. For no rules at all, write a file with an empty list of rules.");
        }

        // Docker makes one when the file that it should mount is missing
        if (entries.Find(Directory.Exists) is { } other)
        {
            throw new RuleFileException($"{other} is a directory, and not a file.");
        }

        if (entries.Count > RuleChecks.MaximumRules)
        {
            throw new RuleFileException($"There are {entries.Count} files in {directory}. There can be {RuleChecks.MaximumRules}.");
        }

        List<(string Name, byte[] Content)> files = [];
        var left = (long)MaximumSize;
        foreach (var entry in entries)
        {
            // On Windows, whoever deploys the files could not write them in this moment
            var stream = new FileStream(entry, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            await using (stream.ConfigureAwait(false))
            {
                left -= stream.Length;
                if (left < 0)
                {
                    throw new RuleFileException($"The files in {directory} are larger than {MaximumSize / 1_000_000} MB.");
                }

                var content = new byte[stream.Length];
                await stream.ReadExactlyAsync(content, cancellationToken).ConfigureAwait(false);
                files.Add((Path.GetFileName(entry), content));
            }
        }

        return files;
    }
}
