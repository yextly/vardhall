namespace Yextly.Vardhall.Hub.Rules;

/// <summary>The directory whose files say which rules there are, and whether it could be read the last time.</summary>
/// <param name="path">Null when there is none. Then people write all the rules.</param>
internal sealed class RuleDirectory(string? path)
{
    public const string PathOption = "rules-directory";

    // Reading takes less than a second. A volume that is gone can also hang for good
    private static readonly TimeSpan _patience = TimeSpan.FromMinutes(2);

    private readonly Lock _lock = new();
    private string? _failure;
    private DateTimeOffset? _startedAt;

    public string? Path => path;

    /// <summary>The rules that no file had the last time. Only the loop uses it.</summary>
    public IReadOnlySet<Guid> Missing { get; set; } = new HashSet<Guid>();

    public void Start(DateTimeOffset now)
    {
        lock (_lock)
        {
            _startedAt = now;
        }
    }

    /// <param name="failure">Why the files were not used. Null when they were.</param>
    public void End(string? failure)
    {
        lock (_lock)
        {
            (_startedAt, _failure) = (null, failure);
        }
    }

    /// <summary>Why the rules may not be what the files say. Null when they are, or when nobody looked yet.</summary>
    public string? FindFailure(DateTimeOffset now)
    {
        lock (_lock)
        {
            return now - _startedAt > _patience ? $"Reading {path} does not end." : _failure;
        }
    }

    /// <summary>The file that decides about a rule. Null when people do it on the page.</summary>
    /// <param name="source">The file that it came from.</param>
    public string? FindFile(string? source) => path == null ? null : source;

    /// <param name="configuration">The options.</param>
    /// <param name="hasDatabase">The rules are kept there.</param>
    /// <exception cref="WebHostException">The options say something that cannot work.</exception>
    public static RuleDirectory Read(IConfiguration configuration, bool hasDatabase)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var path = configuration[PathOption]?.Trim();
        if (path == "")
        {
            throw new WebHostException($"--{PathOption} needs a directory.");
        }

        if (path == null)
        {
            return new RuleDirectory(null);
        }

        return hasDatabase ? new RuleDirectory(path) : throw new WebHostException($"--{PathOption} needs a sign-in, because the rules are kept in its database.");
    }
}
