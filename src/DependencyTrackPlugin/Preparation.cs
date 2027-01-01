using System.Net;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Settings;

namespace Yextly.Vardhall.DependencyTrackPlugin;

/// <summary>Brings Dependency-Track from any state to the one that the plugin needs. It can stop at every step and run again.</summary>
internal sealed class Preparation
{
    public const string Administrator = "admin";

    /// <summary>Of every new Dependency-Track.</summary>
    public const string FirstPassword = "admin";

    public const string TeamName = "Vardhall plugin";

    private const string SourcePrefix = "vuln-data-source/";

    // The first start makes the tables
    private static readonly TimeSpan _patience = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan _pause = TimeSpan.FromSeconds(5);
    private static readonly string[] _permissions = ["VIEW_PORTFOLIO", "VIEW_VULNERABILITY", "VIEW_POLICY_VIOLATION", "SYSTEM_CONFIGURATION_READ", "BOM_UPLOAD", "PROJECT_CREATION_UPLOAD", "PORTFOLIO_MANAGEMENT_UPDATE"];

    private readonly HttpClient _client;
    private readonly Uri _address;
    private readonly string _password;
    private readonly TimeProvider _time;
    private readonly TextWriter _output;
    private readonly TextWriter _error;

    /// <param name="client">Must not follow redirects, or the password could be sent to another server.</param>
    /// <param name="address">The address of Dependency-Track, without "/api".</param>
    /// <param name="password">The one that the administrator has, or gets.</param>
    /// <param name="time">The clock.</param>
    /// <param name="output">What was done.</param>
    /// <param name="error">What went wrong.</param>
    public Preparation(HttpClient client, Uri address, string password, TimeProvider time, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(password);

        _client = client;
        _address = address;
        _password = password;
        _time = time;
        _output = output;
        _error = error;
    }

    /// <param name="settings">The file of "vardhall configure".</param>
    /// <param name="keyFile">Gets the new key at the very end.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <exception cref="HubException">Dependency-Track is not prepared.</exception>
    public async Task RunAsync(FileInfo settings, FileInfo keyFile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(keyFile);

        keyFile.Delete();
        var client = new DependencyTrackClient(_client, _address, await WaitForSessionAsync(cancellationToken).ConfigureAwait(false), isSession: true);

        if (await ConfigureCommand.RunAsync(new HubConfigurator(client), settings, dryRun: false, _output, _error, cancellationToken).ConfigureAwait(false) != ConfigureCommand.Done)
        {
            throw new HubException("It does not have all of the settings.");
        }

        await LoadNewSourcesAsync(client, settings, cancellationToken).ConfigureAwait(false);
        await WriteAsync(keyFile, await CreateKeyAsync(client, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        _output.WriteLine("Dependency-Track is ready, and the plugin has a new key");
    }

    private async Task<string> WaitForSessionAsync(CancellationToken cancellationToken)
    {
        var start = _time.GetTimestamp();
        var last = "";
        while (true)
        {
            try
            {
                return await SignInAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (HubException ex) when (ex.CanPassByItself && (_time.GetElapsedTime(start) < _patience))
            {
                if (ex.Message != last)
                {
                    last = ex.Message;
                    _output.WriteLine($"Waiting for Dependency-Track. {last}");
                }

                await Task.Delay(_pause, _time, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<string> SignInAsync(CancellationToken cancellationToken)
    {
        if (await PostAsync("login", new() { ["username"] = Administrator, ["password"] = _password }, cancellationToken).ConfigureAwait(false) is { } session)
        {
            return session;
        }

        var change = new Dictionary<string, string> { ["username"] = Administrator, ["password"] = FirstPassword, ["newPassword"] = _password, ["confirmPassword"] = _password };
        if (await PostAsync("forceChangePassword", change, cancellationToken).ConfigureAwait(false) == null)
        {
            throw new HubException($"It refuses the password for \"{Administrator}\". It was changed in Dependency-Track or in its Secret, or the Secret belongs to another database. Correct the Secret, or change the password in Dependency-Track.");
        }

        _output.WriteLine($"The account \"{Administrator}\" has its own password now");
        return await PostAsync("login", new() { ["username"] = Administrator, ["password"] = _password }, cancellationToken).ConfigureAwait(false)
            ?? throw new HubException($"It refuses the password that \"{Administrator}\" just got.");
    }

    /// <returns>The answer, which is only text. Null when the password is wrong.</returns>
    private async Task<string?> PostAsync(string action, Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        try
        {
            using var content = new FormUrlEncodedContent(form);
            using var response = await _client.PostAsync(new Uri($"{_address.AbsoluteUri.TrimEnd('/')}/api/v1/user/{action}"), content, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return null;
            }

            return response.IsSuccessStatusCode
                ? await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)
                : throw new HubException($"Dependency-Track answered {(int)response.StatusCode} to {action}.", response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException { InnerException: TimeoutException })
        {
            throw new HubException($"Dependency-Track could not be used: {ConnectionSettings.GetMessage(ex)}", ex);
        }
    }

    // Dependency-Track tries each source right after its very first start, when most of them are still off. The next time is at night
    private async Task LoadNewSourcesAsync(DependencyTrackClient client, FileInfo settings, CancellationToken cancellationToken)
    {
        var wanted = HubSettings.Read(await File.ReadAllBytesAsync(settings.FullName, cancellationToken).ConfigureAwait(false));
        foreach (var name in wanted.Extensions.Where(x => x.Key.StartsWith(SourcePrefix, StringComparison.Ordinal) && JsonNode.DeepEquals(x.Value["enabled"], true)).Select(x => x.Key[SourcePrefix.Length..]))
        {
            var path = $"/v2/vuln-data-sources/{Uri.EscapeDataString(name)}/mirror-runs";
            try
            {
                await client.SendAsync(HttpMethod.Get, $"{path}/latest", null, cancellationToken).ConfigureAwait(false);
            }
            catch (HubException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                await LoadAsync(client, path, cancellationToken).ConfigureAwait(false);
                _output.WriteLine($"Dependency-Track loads {name} for the first time");
            }
        }
    }

    private static async Task LoadAsync(DependencyTrackClient client, string path, CancellationToken cancellationToken)
    {
        try
        {
            await client.SendAsync(HttpMethod.Post, path, null, cancellationToken).ConfigureAwait(false);
        }
        catch (HubException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
        {
            // It started by itself in the meantime
        }
    }

    // Nobody can read an old key again. Its team goes too, so the new one has only these permissions. Without its team, a key would stay
    private static async Task<string> CreateKeyAsync(DependencyTrackClient client, CancellationToken cancellationToken)
    {
        foreach (var old in (await client.GetListAsync("/v1/team", cancellationToken).ConfigureAwait(false)).Where(x => DependencyTrackClient.GetText(x, "name") == TeamName))
        {
            foreach (var key in old["apiKeys"] as JsonArray ?? [])
            {
                await client.SendAsync(HttpMethod.Delete, $"/v1/team/key/{Uri.EscapeDataString(GetRequired(key, "publicId"))}", null, cancellationToken).ConfigureAwait(false);
            }

            await client.SendJsonAsync(HttpMethod.Delete, "/v1/team", new JsonObject { ["uuid"] = old["uuid"]!.DeepClone(), ["name"] = TeamName }, cancellationToken).ConfigureAwait(false);
        }

        var team = GetRequired(await client.SendJsonAsync(HttpMethod.Put, "/v1/team", new JsonObject { ["name"] = TeamName }, cancellationToken).ConfigureAwait(false), "uuid");
        foreach (var permission in _permissions)
        {
            await client.SendAsync(HttpMethod.Post, $"/v1/permission/{permission}/team/{team}", null, cancellationToken).ConfigureAwait(false);
        }

        var (created, _) = await client.SendAsync(HttpMethod.Put, $"/v1/team/{team}/key", null, cancellationToken).ConfigureAwait(false);
        return GetRequired(created, "key");
    }

    private static string GetRequired(JsonNode? item, string name) =>
        DependencyTrackClient.GetText(item, name) ?? throw new HubException($"Dependency-Track did not send \"{name}\". Is this Dependency-Track 5?");

    private static async Task WriteAsync(FileInfo file, string key, CancellationToken cancellationToken)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        var writer = new StreamWriter(file.FullName, options);
        await using (writer.ConfigureAwait(false))
        {
            await writer.WriteAsync(key.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }
}
