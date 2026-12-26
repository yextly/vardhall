using System.CommandLine;
using System.Net;
using Yextly.Vardhall.Collector.Hub;

namespace Yextly.Vardhall.Collector.Uploads;

internal static class UploadCommand
{
    public const int Done = 0;
    public const int Failed = 1;

    public const int MaximumAttempts = 6;
    public const int MaximumChecks = 300;

    private static readonly TimeSpan _checkInterval = TimeSpan.FromSeconds(2);

    public static Command Create()
    {
        var sbom = new Option<FileInfo>("--sbom")
        {
            Description = "The CycloneDX file to upload",
            Required = true,
        };
        var name = new Option<string>("--name")
        {
            Description = "The name in the hub. For a container, its repository with the registry",
            Required = true,
        };
        var version = new Option<string>("--version")
        {
            Description = "The version in the hub. For a container, its tag",
            Required = true,
        };
        var latest = new Option<bool>("--latest")
        {
            Description = "This is the newest build of that name. It has effect only the first time a version is uploaded",
        };
        var line = new Option<string?>("--line")
        {
            Description = "The version line of the build, such as 1.4. The newest build of each line stays checked. It has effect only the first time a version is uploaded",
        };
        var hub = HubConnection.CreateOption();

        var command = new Command("upload", "Uploads an SBOM to the hub and waits until it is imported") { sbom, name, version, latest, line, hub };
        command.SetAction((result, cancellationToken) => RunAsync(
            result.GetRequiredValue(sbom),
            result.GetRequiredValue(name),
            result.GetRequiredValue(version),
            result.GetValue(latest),
            result.GetValue(line),
            result.GetRequiredValue(hub),
            cancellationToken));
        return command;
    }

    private static async Task<int> RunAsync(FileInfo sbom, string name, string version, bool isLatest, string? line, string address, CancellationToken cancellationToken)
    {
        try
        {
            using var connection = HubConnection.Open(address);
            return await RunAsync(connection.Hub, sbom, name, version, isLatest, line, Task.Delay, Console.Out, Console.Error, cancellationToken).ConfigureAwait(false);
        }
        catch (HubException ex)
        {
            Console.Error.WriteLine($"Nothing was uploaded. {ex.Message}");
            return Failed;
        }
    }

    /// <param name="hub">Where the SBOM goes.</param>
    /// <param name="sbom">The file.</param>
    /// <param name="name">The name in the hub.</param>
    /// <param name="version">The version in the hub.</param>
    /// <param name="isLatest">Whether this is the newest build of that name.</param>
    /// <param name="line">The version line of the build. Null for none.</param>
    /// <param name="wait">Waits for some time. Tests replace it.</param>
    /// <param name="output">Receives the result.</param>
    /// <param name="error">Receives the problems.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    public static async Task<int> RunAsync(IHub hub, FileInfo sbom, string name, string version, bool isLatest, string? line, Func<TimeSpan, CancellationToken, Task> wait, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentNullException.ThrowIfNull(sbom);
        ArgumentNullException.ThrowIfNull(wait);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        SbomUpload upload;
        try
        {
            upload = SbomUpload.Create(await File.ReadAllBytesAsync(sbom.FullName, cancellationToken).ConfigureAwait(false), name, version, isLatest, line);
        }
        catch (Exception ex) when (ex is CollectionException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"Nothing was uploaded. {ex.Message}");
            return Failed;
        }

        try
        {
            var token = await SendAsync(hub, upload, wait, error, cancellationToken).ConfigureAwait(false);
            var state = await WaitForImportAsync(hub, token, wait, cancellationToken).ConfigureAwait(false);

            if (state == ImportState.Completed)
            {
                output.WriteLine($"Uploaded {upload}, {upload.Type}, {upload.ComponentCount} components");
                return Done;
            }

            error.WriteLine(state == ImportState.Failed
                ? $"{upload}: the hub accepted the SBOM but could not import it. Its log has the reason."
                : $"{upload}: the hub accepted the SBOM but has not imported it yet. Check it there, or upload it again.");
        }
        catch (HubException ex)
        {
            error.WriteLine($"{upload}: {ex.Message}");
            if (ex.StatusCode == HttpStatusCode.BadRequest)
            {
                // Dependency-Track creates the entry before it validates the file
                error.WriteLine("The hub may have an empty entry for it now, which looks safe. Upload a valid SBOM with the same name and version.");
            }
        }

        return Failed;
    }

    // An upload can be repeated: the second one finds the entry of the first and replaces its content
    private static async Task<Guid> SendAsync(IHub hub, SbomUpload upload, Func<TimeSpan, CancellationToken, Task> wait, TextWriter error, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await hub.UploadAsync(upload, cancellationToken).ConfigureAwait(false);
            }
            catch (HubException ex) when (ex.CanPassByItself && (attempt < MaximumAttempts))
            {
                error.WriteLine($"Attempt {attempt} of {MaximumAttempts}: {ex.Message}");
            }

            // Uploads that disturbed each other must not try again at the same moment
#pragma warning disable CA5394
            await wait(TimeSpan.FromSeconds(Math.Pow(2, attempt - 1) * (0.5 + Random.Shared.NextDouble())), cancellationToken).ConfigureAwait(false);
#pragma warning restore CA5394
        }
    }

    private static async Task<ImportState> WaitForImportAsync(IHub hub, Guid token, Func<TimeSpan, CancellationToken, Task> wait, CancellationToken cancellationToken)
    {
        for (var check = 1; check <= MaximumChecks; check++)
        {
            try
            {
                var state = await hub.GetImportStateAsync(token, cancellationToken).ConfigureAwait(false);
                if (state != ImportState.Running)
                {
                    return state;
                }
            }
            catch (HubException ex) when (ex.CanPassByItself && (check < MaximumChecks))
            {
                // The SBOM is already there. A short failure of the hub must not fail the build
            }

            await wait(_checkInterval, cancellationToken).ConfigureAwait(false);
        }

        return ImportState.Running;
    }
}
