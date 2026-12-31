using System.Globalization;
using Yextly.Vardhall.Collector;
using Yextly.Vardhall.Collector.Uploads;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.SignIn;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Hub.Views;

namespace Yextly.Vardhall.Hub.Commands;

/// <summary>Replaces the SBOM of a VM, one upload at a time, and never with an older one.</summary>
internal sealed class VmUploads(IVmStore store, HubReader reader, LimitCache limits, TimeProvider clock)
{
    // Clocks can differ
    private static readonly TimeSpan _tolerance = TimeSpan.FromHours(1);

    /// <summary>Whether an SBOM was ever sent for this VM. It can be deleted since.</summary>
    public async Task<bool> IsKnownAsync(string name, CancellationToken cancellationToken) => await store.FindAsync(name, cancellationToken).ConfigureAwait(false) != null;

    /// <param name="upload">The SBOM of a VM.</param>
    /// <param name="send">Sends it to the hub.</param>
    /// <param name="cancellationToken">Stops it before it is sent.</param>
    /// <returns>With what the sender should know. Null for nothing.</returns>
    /// <exception cref="CollectionException">It is older or from the future, so it was not sent.</exception>
    /// <exception cref="PluginFailureException">Another one is being sent, or nobody knows what happened to this one.</exception>
    public async Task<(Guid? Id, string Refusal, string? Note)> SendAsync(SbomUpload upload, Func<Task<(Guid? Id, string Refusal)>> send, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(upload);
        ArgumentNullException.ThrowIfNull(send);

        // No later one would be newer
        var createdAt = upload.CreatedAt!.Value;
        if (createdAt > clock.GetUtcNow() + _tolerance)
        {
            throw new CollectionException($"The SBOM is from the future, {Describe(createdAt)}. Is the clock of the VM right?");
        }

        try
        {
            var turn = await store.TryLockAsync(upload.Name, cancellationToken).ConfigureAwait(false)
                ?? throw new PluginFailureException("Another SBOM for this VM is being uploaded. Try again in a moment.", canPassByItself: true);
            await using (turn.ConfigureAwait(false))
            {
                var before = await store.FindAsync(upload.Name, cancellationToken).ConfigureAwait(false);
                var isOlder = createdAt < before?.SbomCreatedAt;
                if (isOlder && await IsStoredAsync(upload.Name, cancellationToken).ConfigureAwait(false))
                {
                    throw new CollectionException($"The SBOM is from {Describe(createdAt)}, and a newer one, from {Describe(before!.SbomCreatedAt)}, was uploaded before. Nothing was changed.");
                }

                // Before it is sent, because without an answer nobody knows whether it was stored, and then an older one must not replace it
                var percent = (await limits.GetAsync(cancellationToken).ConfigureAwait(false)).ShortSbomPercent;
                var after = Create(isOlder ? null : before, upload, percent);
                await store.SaveAsync(after, cancellationToken).ConfigureAwait(false);

                var (id, refusal) = await SendAsync(send).ConfigureAwait(false);
                if (id == null)
                {
                    await TakeBackAsync(upload.Name, before).ConfigureAwait(false);
                }

                return (id, refusal, after.ShortUploads > 0 ? $"This SBOM can be incomplete. It has {after.Components} different components, and an earlier one had {after.UsualComponents}. What is missing in an SBOM is not checked. Look at what creates it." : null);
            }
        }
        catch (Exception ex) when (SignInSetup.IsFromDatabase(ex))
        {
            throw new PluginFailureException("Nothing was uploaded, because the database of Vardhall did not answer. Upload it again.", canPassByItself: true);
        }
    }

    private static async Task<(Guid? Id, string Refusal)> SendAsync(Func<Task<(Guid? Id, string Refusal)>> send)
    {
        try
        {
            return await send().ConfigureAwait(false);
        }
        catch (PluginFailureException ex)
        {
            throw new PluginFailureException($"{ex.Message} The SBOM may have been stored. Upload it again.", ex.CanPassByItself) { Cause = ex.Cause };
        }
    }

    private async Task TakeBackAsync(string name, StoredVm? before)
    {
        try
        {
            await (before == null ? store.RemoveAsync(name, CancellationToken.None) : store.SaveAsync(before, CancellationToken.None)).ConfigureAwait(false);
        }
        catch (Exception ex) when (SignInSetup.IsFromDatabase(ex))
        {
            // The sender gets the refusal. Until the next newer SBOM, an older one is refused without need
        }
    }

    // As on the page of a build, where the last builds are still there to compare with
    private static StoredVm Create(StoredVm? before, SbomUpload upload, int percent)
    {
        var (createdAt, components) = (upload.CreatedAt!.Value, upload.DifferentComponents);
        if ((before != null) && (before.SbomCreatedAt == createdAt) && (before.Components == components))
        {
            return before;
        }

        var isShort = (before != null) && (before.ShortUploads < BuildView.MostBefore) && BuildView.IsShorter(before.UsualComponents, components, percent);
        return new StoredVm
        {
            Name = upload.Name,
            SbomCreatedAt = createdAt,
            Components = components,
            UsualComponents = isShort ? before!.UsualComponents : components,
            ShortUploads = isShort ? before!.ShortUploads + 1 : 0,
        };
    }

    // Somebody can delete it in Dependency-Track
    private async Task<bool> IsStoredAsync(string name, CancellationToken cancellationToken) =>
        (await reader.ReadCurrentBuildsAsync(cancellationToken).ConfigureAwait(false)).Projects.Any(x => x.IsVm && (x.Version == null) && (x.Name == name));

    private static string Describe(DateTimeOffset time) => $"{time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} UTC";
}
