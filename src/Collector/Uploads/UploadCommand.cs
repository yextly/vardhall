using System.CommandLine;
using System.Net;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;

namespace Yextly.Vardhall.Collector.Uploads;

internal static class UploadCommand
{
    public const int Done = 0;
    public const int Failed = 1;

    public const int MaximumAttempts = 6;
    public const int MaximumChecks = 300;

    private static readonly TimeSpan _checkInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _maximumCheck = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan _maximumWait = TimeSpan.FromMinutes(10);

    public static Command Create()
    {
        var sbom = new Option<FileInfo>("--sbom")
        {
            Description = "The CycloneDX file to upload",
            Required = true,
        };
        var name = new Option<string>("--name")
        {
            Description = "The name in the hub. For a container, its repository with the registry. For a bundle, a name that no application has. For a VM, its host name",
            Required = true,
        };
        var version = new Option<string?>("--version")
        {
            Description = "The version in the hub. For a container, its tag. Needed for everything but a VM, which has none",
        };
        var type = new Option<string?>("--type")
        {
            Description = "Says that the SBOM describes a VM, which can be a physical server too. Needed for an SBOM of Syft, which looks the same for a server and for a folder. The new SBOM replaces the one before",
        };
        type.AcceptOnlyFromAmong(SbomUpload.Vm);
        var latest = new Option<bool>("--latest")
        {
            Description = "This is the newest build of that name. It has effect only the first time a version is uploaded",
        };
        var line = new Option<string?>("--line")
        {
            Description = "The version line of the build, such as 1.4. The newest build of each line stays checked. It has effect only the first time a version is uploaded",
        };
        var contains = new Option<string[]>("--contains")
        {
            Description = "Only for a container: the path of an application inside, such as applications/shop-cart/3.1.0. Repeat it for each one. Without it, what an earlier upload or a bundle says stays",
        };
        var noEnrich = new Option<bool>("--no-enrich")
        {
            Description = "Adds no names. For an SBOM that vardhall enrich has changed before, such as on another computer. Otherwise problems can be missed",
        };
        var hub = VardhallConnection.CreateOption("Uploading SBOMs");

        var command = new Command("upload", "Adds the missing names to an SBOM, as enrich does, uploads it to the hub and waits until it is imported") { sbom, name, version, type, latest, line, contains, noEnrich, hub };
        command.SetAction((result, cancellationToken) => RunAsync(
            result.GetRequiredValue(sbom),
            result.GetRequiredValue(name),
            result.GetValue(version),
            result.GetValue(latest),
            result.GetValue(line),
            result.GetValue(contains) ?? [],
            result.GetRequiredValue(hub),
            result.GetValue(type) != null,
            !result.GetValue(noEnrich),
            cancellationToken));
        return command;
    }

    private static async Task<int> RunAsync(FileInfo sbom, string name, string? version, bool isLatest, string? line, IReadOnlyList<string> contains, string address, bool isVm, bool addsNames, CancellationToken cancellationToken)
    {
        try
        {
            using var connection = VardhallConnection.Open(address);
            return await RunAsync(connection.Client, sbom, name, version, isLatest, line, contains, Task.Delay, Console.Out, Console.Error, cancellationToken, isVm, addsNames).ConfigureAwait(false);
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
    /// <param name="version">The version in the hub. Null for a VM.</param>
    /// <param name="isLatest">Whether this is the newest build of that name.</param>
    /// <param name="line">The version line of the build. Null for none.</param>
    /// <param name="contains">The paths of the applications inside a container.</param>
    /// <param name="wait">Waits for some time. Tests replace it.</param>
    /// <param name="output">Receives the result.</param>
    /// <param name="error">Receives the problems.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <param name="isVm">Whether the SBOM is about a VM. It can say it itself too.</param>
    /// <param name="addsNames">Whether the missing names are added before the SBOM is sent.</param>
    public static async Task<int> RunAsync(VardhallClient hub, FileInfo sbom, string name, string? version, bool isLatest, string? line, IReadOnlyList<string> contains, Func<TimeSpan, CancellationToken, Task> wait, TextWriter output, TextWriter error, CancellationToken cancellationToken, bool isVm = false, bool addsNames = true)
    {
        ArgumentNullException.ThrowIfNull(hub);
        ArgumentNullException.ThrowIfNull(sbom);
        ArgumentNullException.ThrowIfNull(wait);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        SbomUpload upload;
        try
        {
            upload = SbomUpload.Create(await File.ReadAllBytesAsync(sbom.FullName, cancellationToken).ConfigureAwait(false), name, version, isLatest, line, contains, isVm, addsNames);
        }
        catch (Exception ex) when (ex is CollectionException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"Nothing was uploaded. {ex.Message}");
            return Failed;
        }

        UploadReceipt receipt;
        try
        {
            receipt = await SendAsync(hub, upload, wait, error, cancellationToken).ConfigureAwait(false);
        }
        catch (HubException ex)
        {
            error.WriteLine($"{upload}: {ex.Message}");
            // The hub answers with this when Dependency-Track refused the file. After the others nothing reached it
            if (ex.CanPassByItself || (ex.StatusCode is null or HttpStatusCode.UnprocessableEntity))
            {
                WriteEmptyEntry(upload, error);
            }

            return Failed;
        }

        ImportState state;
        try
        {
            state = await WaitForImportAsync(hub, receipt.Id, wait, error, cancellationToken).ConfigureAwait(false);
        }
        catch (HubException ex)
        {
            error.WriteLine($"{upload}: the hub accepted the SBOM, but does not tell whether it was imported. {ex.Message}");
            return Failed;
        }

        switch (state)
        {
            case ImportState.Completed:
                output.WriteLine($"Uploaded {upload}, {SbomUpload.Show(upload.Type)}, {upload.ComponentCount} components");
                if (receipt.Path is { } path)
                {
                    output.WriteLine(upload.Type == SbomUpload.Vm ? $"{path} has only this SBOM now. The next upload replaces it{(receipt.Until is { } end ? $". It counts by itself until {RenewCommand.FormatDay(end)}, and longer while something has it or runs on it" : "")}" : receipt.Until is { } until ? $"{path} counts by itself until {RenewCommand.FormatDay(until)}. It counts longer while something that runs has it inside, and while it is the newest of its version line" : $"{path} stays while it is the latest");
                }

                foreach (var message in upload.Enrichment?.Describe() ?? [])
                {
                    output.WriteLine(message);
                }

                foreach (var note in receipt.Notes)
                {
                    output.WriteLine(note);
                }

                foreach (var container in upload.ContainersWithoutApplications)
                {
                    output.WriteLine($"The bundle lists no application in {container}");
                }

                return Done;
            case ImportState.Failed:
                error.WriteLine($"{upload}: the hub accepted the SBOM but could not import it. Its log has the reason.");
                WriteEmptyEntry(upload, error);
                return Failed;
            default:
                error.WriteLine($"{upload}: the hub accepted the SBOM but has not imported it yet. Check it there, or upload it again.");
                return Failed;
        }
    }

    // Dependency-Track creates the entry, and moves the mark of the latest build to it, before it reads the file
    private static void WriteEmptyEntry(SbomUpload upload, TextWriter error)
    {
        error.WriteLine($"The hub may have an empty entry for it now, which looks safe{(upload.IsLatest ? " and counts as the latest build" : "")}. Upload a valid SBOM with the same name{(upload.Type == SbomUpload.Vm ? "" : " and version")}.");

        // Otherwise somebody looks for the reason in a file that was not sent
        if (upload.Enrichment?.CanHaveChanged == true)
        {
            error.WriteLine("The missing names were added before it was sent, so it can differ from your file. \"vardhall enrich\" writes it with them.");
        }
    }

    // An upload can be repeated: the second one finds the entry of the first and replaces its content
    private static async Task<UploadReceipt> SendAsync(VardhallClient hub, SbomUpload upload, Func<TimeSpan, CancellationToken, Task> wait, TextWriter error, CancellationToken cancellationToken)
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

    private static async Task<ImportState> WaitForImportAsync(VardhallClient hub, Guid token, Func<TimeSpan, CancellationToken, Task> wait, TextWriter error, CancellationToken cancellationToken)
    {
        // The checks alone are no limit, because a hub that does not answer makes each of them slow
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_maximumWait);
        var isReported = false;

        try
        {
            for (var check = 1; check <= MaximumChecks; check++)
            {
                string problem;
                try
                {
                    using var single = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
                    single.CancelAfter(_maximumCheck);
                    var state = await hub.GetImportStateAsync(token, single.Token).ConfigureAwait(false);
                    if (state != ImportState.Running)
                    {
                        return state;
                    }

                    problem = "";
                }
                catch (HubException ex) when (ex.CanPassByItself && (check < MaximumChecks))
                {
                    problem = ex.Message;
                }
                catch (OperationCanceledException) when (!limit.IsCancellationRequested)
                {
                    problem = "The hub does not answer.";
                }

                // The SBOM is already there. A short failure of the hub must not fail the build
                if ((problem.Length > 0) && !isReported)
                {
                    error.WriteLine($"Still waiting for the import. {problem}");
                    isReported = true;
                }

                await wait(_checkInterval, limit.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The time is over
        }

        return ImportState.Running;
    }
}
