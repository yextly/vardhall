using System.Net;
using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.Tests;
using Yextly.Vardhall.DependencyTrackPlugin;

namespace Yextly.Vardhall.Plugins.Tests;

/// <summary>Adds to <see cref="FakeHubSettings"/> the accounts, teams and loads of Dependency-Track 5.2.3, as they are after an installation.</summary>
internal sealed class FakeInstallation : DelegatingHandler
{
    private const string Session = "session-of-the-administrator";

    public FakeInstallation()
        : base(new FakeHubSettings())
    {
        Server.Extensions["vuln-data-source/osv"] = new() { ["enabled"] = false };
        Server.Extensions["vuln-data-source/nvd"] = new() { ["enabled"] = true };
        Server.Extensions["vuln-data-source/github"] = new() { ["enabled"] = true };
    }

    public FakeHubSettings Server => (FakeHubSettings)InnerHandler!;

    public string Password { get; set; } = Preparation.FirstPassword;

    /// <summary>With their permissions.</summary>
    public List<(JsonObject Team, List<string> Permissions)> Teams { get; } = [];

    /// <summary>With the team of each. A key stays without it when only the team is deleted.</summary>
    public Dictionary<string, string?> Keys { get; } = [];

    /// <summary>What was loaded at least once.</summary>
    public HashSet<string> Loaded { get; } = ["nvd"];

    public List<string> Requests { get; } = [];

    /// <summary>Answers instead of the fake when it returns something. It gets the method and the path after "/api".</summary>
    public Func<string, HttpResponseMessage?> Override { get; set; } = _ => null;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath["/api".Length..];
        var parts = path.Split('/');
        var name = $"{request.Method} {path}";
        Requests.Add(name);
        if (Override(name) is { } response)
        {
            return response;
        }

        if (parts[2] == "user")
        {
            var form = System.Web.HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(cancellationToken));
            return ChangePassword(parts[3], form["password"]!, form["newPassword"]);
        }

        if (request.Headers.Authorization?.ToString() != $"Bearer {Session}")
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        switch (parts[2])
        {
            case "team" when request.Method == HttpMethod.Get:
                var list = Answer(new JsonArray([.. Teams.Select(x => CreateTeam(x.Team))]));
                list.Headers.Add("X-Total-Count", $"{Teams.Count}");
                return list;

            case "team" when request.Method == HttpMethod.Delete && parts.Length == 5:
                Assert.Equal("key", parts[3]);
                var deleted = Keys.Single(x => (x.Value != null) && (GetPublicId(x.Key) == parts[4])).Key;
                Keys.Remove(deleted);
                return new HttpResponseMessage(HttpStatusCode.NoContent);

            case "team" when request.Method == HttpMethod.Delete:
                var old = await ReadAsync(request, cancellationToken);
                Assert.Equal(1, Teams.RemoveAll(x => JsonNode.DeepEquals(x.Team["uuid"], old["uuid"])));
                foreach (var orphan in Keys.Where(x => x.Value == old["uuid"]!.GetValue<string>()).Select(x => x.Key).ToList())
                {
                    Keys[orphan] = null;
                }

                return new HttpResponseMessage(HttpStatusCode.NoContent);

            case "team" when parts.Length == 3:
                var team = await ReadAsync(request, cancellationToken);
                team["uuid"] = Guid.NewGuid().ToString();
                Teams.Add((team, []));
                return Answer(team.DeepClone());

            case "team":
                Assert.Single(Teams, x => x.Team["uuid"]!.GetValue<string>() == parts[3]);
                var key = $"odt_{Guid.NewGuid():N}";
                Keys.Add(key, parts[3]);
                return Answer(new JsonObject { ["key"] = key, ["publicId"] = GetPublicId(key) });

            case "permission":
                Teams.Single(x => x.Team["uuid"]!.GetValue<string>() == parts[5]).Permissions.Add(parts[3]);
                return Answer(new JsonObject());

            case "vuln-data-sources" when request.Method == HttpMethod.Get:
                return Loaded.Contains(parts[3]) ? Answer(new JsonObject { ["status"] = "COMPLETED" }) : new HttpResponseMessage(HttpStatusCode.NotFound);

            case "vuln-data-sources":
                Assert.True(Server.Extensions[$"vuln-data-source/{parts[3]}"]["enabled"]!.GetValue<bool>());
                Loaded.Add(parts[3]);
                return new HttpResponseMessage(HttpStatusCode.Accepted);

            default:
                return await base.SendAsync(request, cancellationToken);
        }
    }

    private JsonObject CreateTeam(JsonObject team)
    {
        var result = (JsonObject)team.DeepClone();
        result["apiKeys"] = new JsonArray([.. Keys.Where(x => x.Value == team["uuid"]!.GetValue<string>()).Select(x => new JsonObject { ["publicId"] = GetPublicId(x.Key) })]);
        return result;
    }

    private static string GetPublicId(string key) => key[4..12];

    private HttpResponseMessage ChangePassword(string action, string password, string? newPassword)
    {
        // The first password cannot sign in, only change itself
        if ((password != Password) || ((action == "login") && (password == Preparation.FirstPassword)))
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        Password = newPassword ?? Password;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(action == "login" ? Session : "") };
    }

    private static async Task<JsonObject> ReadAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        (JsonObject)JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;

    private static HttpResponseMessage Answer(JsonNode body) => new(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString()) };
}
