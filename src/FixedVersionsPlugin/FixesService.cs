using System.Globalization;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.FixedVersionsPlugin;

/// <param name="Release">For people, such as ".NET releases 11.0".</param>
/// <param name="Fixes">Its file.</param>
internal sealed record ReleaseSource(string Release, DailySource<PackageFixes> Fixes);

/// <summary>The files of both plugins, by the id of the plugin.</summary>
internal sealed class ReleaseSources(IReadOnlyDictionary<string, IReadOnlyList<ReleaseSource>> all) : IDisposable
{
    public IReadOnlyList<ReleaseSource> Get(string plugin) => all[plugin];

    public void Dispose()
    {
        foreach (var source in all.Values.SelectMany(x => x))
        {
            source.Fixes.Dispose();
        }
    }
}

/// <summary>Offers all the fixes that the makers publish.</summary>
internal sealed class FixesService(ReleaseSources sources, PluginList plugins, TimeProvider clock) : Fixes.FixesBase
{
    public override async Task GetFixes(FixesRequest request, IServerStreamWriter<FixesPart> responseStream, ServerCallContext context)
    {
        plugins.Require(request.PluginId, PluginKind.Fixes);

        Task WriteAsync(FixesPart part) => responseStream.WriteAsync(part, context.CancellationToken);

        var maximumAge = request.MaximumAge?.ToTimeSpan() ?? FixesAge.Default;
        var results = await Task.WhenAll(sources.Get(request.PluginId).Select(x => TryReadAsync(x, maximumAge, clock, context.CancellationToken))).ConfigureAwait(false);
        var answers = results.Where(x => x.Answer != null).Select(x => (x.Release, Answer: x.Answer!)).ToList();
        if (answers.Count == 0)
        {
            throw new PluginException(results[0].Failure!, canPassByItself: true) { Failure = results[0].Cause };
        }

        var confirmedAt = answers.Min(x => x.Answer.ConfirmedAt);
        // When the oldest release becomes too old, the hub has to ask again. Otherwise it would leave out all of them
        var validFor = answers.Select(x => x.Answer.ValidFor).Append(confirmedAt + maximumAge - clock.GetUtcNow()).Concat(answers.Count < results.Length ? [DailySource.PauseAfterFailure] : []).Min();
        await WriteAsync(new FixesPart { Validity = new Validity { ConfirmedAt = (confirmedAt < clock.GetUtcNow() ? confirmedAt : clock.GetUtcNow()).ToTimestamp(), ValidFor = validFor.ToDuration() } }).ConfigureAwait(false);
        foreach (var failure in results.Select(x => x.Failure).OfType<string>())
        {
            await WriteAsync(new FixesPart { Problem = failure }).ConfigureAwait(false);
        }

        foreach (var cause in results.Select(x => x.Cause).OfType<SourceFailure>())
        {
            await WriteAsync(new FixesPart { Failure = cause }).ConfigureAwait(false);
        }

        foreach (var package in answers.SelectMany(x => x.Answer.Items))
        {
            await WriteAsync(new FixesPart { Package = package }).ConfigureAwait(false);
        }
    }

    // One release that cannot be read must not hide the fixes of the others
    private static async Task<(string Release, DailyAnswer<PackageFixes>? Answer, string? Failure, SourceFailure? Cause)> TryReadAsync(ReleaseSource source, TimeSpan maximumAge, TimeProvider clock, CancellationToken cancellationToken)
    {
        try
        {
            var answer = await source.Fixes.GetAsync(cancellationToken).ConfigureAwait(false);
            var day = answer.ConfirmedAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            // Only this release is left out. Its age would otherwise count for all of them
            if (clock.GetUtcNow() - answer.ConfirmedAt > maximumAge)
            {
                return (source.Release, null, $"{answer.Problem} Its fixes are from {day}, which is too old to use them.".TrimStart(), answer.Failure);
            }

            return (source.Release, answer, answer.Problem == null ? null : $"{answer.Problem} Its fixes are from {day}.", answer.Failure);
        }
        catch (PluginException ex)
        {
            return (source.Release, null, ex.Message, ex.Failure);
        }
    }
}
