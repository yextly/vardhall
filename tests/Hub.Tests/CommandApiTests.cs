using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Tests;
using Yextly.Vardhall.Collector.Uploads;
using Yextly.Vardhall.Hub.Commands;
using Yextly.Vardhall.Plugins.V1;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What the hub does with requests that the commands would never send, and with each kind of key.</summary>
public sealed class CommandApiTests
{
    private const string UploadAddress = "api/v1/uploads?name=shop-service&version=2.0";
    private const string Sbom = """{ "bomFormat": "CycloneDX", "specVersion": "1.6", "metadata": { "component": { "type": "application", "name": "a" } }, "components": [{ "type": "library", "name": "b" }] }""";
    private const string Links = """{ "place": "environments/test", "paths": [], "file": { "name": "test", "isCluster": false, "timestamp": "2026-01-01T00:00:00Z", "isComplete": true, "containers": [{ "name": "registry.example.com/shop", "version": "1" }] }, "isDryRun": false }""";

    private static readonly string ImportAddress = $"api/v1/uploads/{FakeDependencyTrack.Token}";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EachKeyOpensOnlyWhatItIsFor()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        host.Hub.AddBuild("CONTAINER", "registry.example.com/shop", "1");
        var addresses = new (string Method, string Address, string? Content, KeyPurpose? Purpose)[]
        {
            ("POST", UploadAddress, Sbom, KeyPurpose.Upload),
            ("GET", ImportAddress, null, KeyPurpose.Upload),
            ("POST", "api/v1/links", Links, KeyPurpose.Mark),
            ("POST", "api/v1/links/remove", """{ "place": "environments/test", "paths": ["bundles/contoso-suite/7.1"] }""", KeyPurpose.Mark),
            ("POST", "api/v1/retirements", """{ "paths": ["environments/none"], "isDryRun": true }""", KeyPurpose.Retire),
            ("GET", "api/v1/affected?number=CVE-2026-1", null, KeyPurpose.Read),
            ("GET", "api/v1/items?path=containers/", null, KeyPurpose.Read),
            ("GET", "api/overview", null, KeyPurpose.Read),
            ("GET", "api/search?q=shop", null, KeyPurpose.Read),
            ("GET", "api/keys", null, null),
            ("POST", "api/keys", """{ "name": "x", "purpose": "Upload", "expiresOn": "2026-06-01" }""", null),
            ("GET", "api/accounts", null, null),
            ("GET", "api/audit", null, null),
        };

        foreach (var purpose in Enum.GetValues<KeyPurpose>())
        {
            var key = (await CreateKeyAsync(administrator, purpose)).Key;
            foreach (var (method, address, content, needed) in addresses)
            {
                var (status, body) = await SendAsync(host.Client, method, address, key, content);
                Assert.True((status == HttpStatusCode.Forbidden) == (purpose != needed), $"{purpose} {method} {address}: {status} {body}");
                Assert.True((purpose != needed) || ((int)status < 300), $"{purpose} {method} {address}: {status} {body}");
            }
        }

        // A person has another way to do it, or none
        Assert.Equal(HttpStatusCode.Forbidden, (await administrator.SendAsync("POST", UploadAddress, new { })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await administrator.SendAsync("POST", "api/v1/links", new { })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await administrator.SendAsync("POST", "api/v1/retirements", new { })).Status);
        Assert.Equal(HttpStatusCode.OK, (await administrator.SendAsync("GET", "api/v1/affected?number=CVE-2026-1")).Status);
        Assert.Single(host.Hub.Server.Uploads);
    }

    [Fact]
    public async Task WhatAKeyDidIsInTheAuditLog()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        host.Hub.AddBuild("CONTAINER", "registry.example.com/shop", "1");
        var upload = (await CreateKeyAsync(administrator, KeyPurpose.Upload)).Key;
        var mark = (await CreateKeyAsync(administrator, KeyPurpose.Mark)).Key;
        var before = (await ReadAuditAsync(administrator)).Count;

        await SendAsync(host.Client, "POST", UploadAddress, upload, "{}");
        await SendAsync(host.Client, "POST", "api/v1/links", mark, Links.Replace("\"isDryRun\": false", "\"isDryRun\": true", StringComparison.Ordinal));
        Assert.Equal(before, (await ReadAuditAsync(administrator)).Count);

        // The second one has nothing left to change
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host.Client, "POST", "api/v1/links", mark, Links)).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host.Client, "POST", "api/v1/links", mark, Links)).Status);
        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(host.Client, "POST", UploadAddress, upload, Sbom)).Status);
        host.Hub.Override = _ => FakeHub.Refuse(HttpStatusCode.BadRequest, "The schema is wrong");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(host.Client, "POST", UploadAddress, upload, Sbom)).Status);

        Assert.Equal(
            ["Key pipeline Mark: Changed what runs environments/test", "Key pipeline Upload: Sent an SBOM shop-service:2.0"],
            (await ReadAuditAsync(administrator)).Skip(before));
    }

    [Fact]
    public async Task AnUploadIsRecordedAlsoWhenTheSenderIsGone()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        var upload = (await CreateKeyAsync(administrator, KeyPurpose.Upload)).Key;
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Hub.Override = x =>
        {
            if ((x.Method == HttpMethod.Get) || !x.RequestUri!.AbsolutePath.EndsWith("/v1/bom", StringComparison.Ordinal))
            {
                return null;
            }

            arrived.TrySetResult();
            // The fake answers at once otherwise
#pragma warning disable xUnit1031
            answer.Task.Wait(TimeSpan.FromSeconds(30), Token);
#pragma warning restore xUnit1031
            return null;
        };

        using (var stop = CancellationTokenSource.CreateLinkedTokenSource(Token))
        using (var request = CreateRequest("POST", UploadAddress, upload))
        {
            request.Content = new StringContent(Sbom, Encoding.UTF8, "application/json");
            var sending = host.Client.SendAsync(request, stop.Token);
            await arrived.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        }

        // Time for the host to notice it
        await Task.Delay(500, Token);
        answer.SetResult();

        var limit = System.Diagnostics.Stopwatch.StartNew();
        while (!(await ReadAuditAsync(administrator)).Contains("Key pipeline Upload: Sent an SBOM shop-service:2.0"))
        {
            Assert.True(limit.Elapsed < TimeSpan.FromSeconds(30), "The upload is not in the audit log.");
            await Task.Delay(100, Token);
        }
    }

    /// <summary>PostgreSQL takes no zero character, and a name can be longer than the column.</summary>
    [Fact]
    public async Task NoNameKeepsAnEntryOutOfTheAuditLog()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        host.Hub.AddBuild("CONTAINER", "registry.example.com/shop", "1");
        var mark = (await CreateKeyAsync(administrator, KeyPurpose.Mark)).Key;
        var name = $"a\\ud83d\\ude00{new string('b', 200)}{new string('%', 48)}";

        var (status, body) = await SendAsync(host.Client, "POST", "api/v1/links", mark, Links.Replace("environments/test", $"environments/{name.Replace("%", "%25", StringComparison.Ordinal)}", StringComparison.Ordinal).Replace("\"name\": \"test\"", $"\"name\": \"{name}\"", StringComparison.Ordinal));

        Assert.True(status == HttpStatusCode.OK, $"{status} {body}");
        var entry = (await ReadAuditAsync(administrator))[^1];
        Assert.Contains(new string('b', 200), entry, StringComparison.Ordinal);
        Assert.EndsWith("…", entry, StringComparison.Ordinal);
    }

    /// <summary>The SBOM is stored already, so the pipeline must not send it again.</summary>
    [Fact]
    public async Task AnUploadThatCannotBeRecordedIsStillAccepted()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        var upload = (await CreateKeyAsync(administrator, KeyPurpose.Upload)).Key;
        await host.Database.ReadAsync<int>("ALTER TABLE audit_entries RENAME TO audit_entries_away; SELECT 1");

        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(host.Client, "POST", UploadAddress, upload, Sbom)).Status);

        Assert.Contains(host.Lines, x => x.Contains("no entry for this", StringComparison.Ordinal) && x.Contains("shop-service:2.0", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("vardhall_unknown")]
    public async Task WithoutAValidKeyNothingIsRead(string? key)
    {
        await using var host = await SignInHost.StartAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(host.Client, "POST", UploadAddress, key, Sbom)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(host.Client, "POST", "api/v1/links", key, Links)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(host.Client, "GET", "api/v1/affected?number=CVE-2026-1", key)).Status);
        Assert.Empty(host.Hub.Paths);
    }

    [Fact]
    public async Task ATestInstallationWithoutASignInTakesNoUploadsAndNoLinks()
    {
        await using var host = await TestHost.StartAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(host.Client, "POST", UploadAddress, "x", Sbom)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(host.Client, "POST", "api/v1/links", "x", Links)).Status);
        Assert.Empty(host.Hub.Paths);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"\\ud800\"")]
    [InlineData("""{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": "application" } }, "components": [] }""")]
    [InlineData("""{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": "\ud800" } }, "components": 5 }""")]
    [InlineData("""{ "bomFormat": "CycloneDX", "bomFormat": "CycloneDX" }""")]
    [InlineData("""{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": "platform" } }, "components": [null, 5] }""")]
    [InlineData("""{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": "platform" }, "properties": [{ "name": "vardhall:bundle", "value": "true" }, null, 5] }, "components": [null, 5, {}], "dependencies": [null, 5, {}] }""")]
    public async Task AnUploadThatIsNoUsableSbomIsRefusedAndGoesNowhere(string content)
    {
        await using var host = await CommandHost.StartAsync();

        var (status, body) = await SendAsync(host.Client, "POST", UploadAddress, "x", content);

        Assert.True(status == HttpStatusCode.BadRequest, $"{status} {body}");
        Assert.NotEmpty(GetReason(body));
        Assert.Empty(host.Hub.Paths);
    }

    [Fact]
    public async Task AnSbomThatIsVeryDeepIsRefused()
    {
        await using var host = await CommandHost.StartAsync();

        var (status, _) = await SendAsync(host.Client, "POST", UploadAddress, "x", new string('[', 1_000_000));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Empty(host.Hub.Paths);
    }

    [Theory]
    [InlineData("api/v1/uploads")]
    [InlineData("api/v1/uploads?name=shop")]
    [InlineData("api/v1/uploads?name=shop&version=2.0&line=a,b")]
    [InlineData("api/v1/uploads?name=shop%01&version=2.0&line=9")]
    [InlineData("api/v1/uploads?name=shop&version=2.0%7F")]
    public async Task AnUploadNeedsANameAndAVersion(string address)
    {
        await using var host = await CommandHost.StartAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(host.Client, "POST", address, "x", Sbom)).Status);
        Assert.Empty(host.Hub.Paths);
    }

    /// <summary>The command adds the names. Another sender has to do it, or an old Kubernetes would look safe.</summary>
    [Fact]
    public async Task AClusterWithoutThePublishedNamesIsRefused()
    {
        await using var host = await CommandHost.StartAsync();
        const string Cluster = """{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": "platform", "purl": "pkg:k8s/k8s.io%2Fkubernetes@1.33.4" } }, "components": [{ "type": "library", "name": "a" }] }""";

        var (status, body) = await SendAsync(host.Client, "POST", "api/v1/uploads?name=cluster-1&version=1.33.4", "x", Cluster);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("vardhall enrich", GetReason(body), StringComparison.Ordinal);
        Assert.Empty(host.Hub.Paths);
    }

    [Fact]
    public async Task ASmallFileThatBecomesTooLargeIsRefused()
    {
        await using var host = await CommandHost.StartAsync();
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var block = new byte[1024 * 1024];
            for (var written = 0; written <= SbomUpload.MaximumSize; written += block.Length)
            {
                gzip.Write(block);
            }
        }

        Assert.InRange(compressed.Length, 1, 10_000_000);
        var (status, body) = await SendAsync(host.Client, "POST", UploadAddress, "x", compressed.ToArray(), "gzip");

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, status);
        Assert.Contains("100 MB", GetReason(body), StringComparison.Ordinal);
        Assert.Empty(host.Hub.Paths);
    }

    /// <summary>Each entry needs far more memory than its two characters.</summary>
    [Theory]
    [InlineData("components", "0,", "not an object")]
    [InlineData("dependencies", "0,", "entries")]
    [InlineData("components", "{},", "entries")]
    public async Task ASmallFileThatBecomesManyEntriesIsRefused(string property, string entry, string reason)
    {
        await using var host = await CommandHost.StartAsync();
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes($$"""{ "bomFormat": "CycloneDX", "metadata": { "component": { "type": "library" } }, "{{property}}": ["""));
            var block = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(entry, 100_000)));
            for (var written = 0; written < 101; written++)
            {
                gzip.Write(block);
            }

            gzip.Write(Encoding.UTF8.GetBytes($"{entry.TrimEnd(',')}] }}"));
        }

        var (status, body) = await SendAsync(host.Client, "POST", UploadAddress, "x", compressed.ToArray(), "gzip");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains(reason, GetReason(body), StringComparison.Ordinal);
        Assert.Empty(host.Hub.Paths);
    }

    /// <summary>The worker reads a build and writes it back, so an upload in between would lose that it is the latest.</summary>
    [Fact]
    public async Task AnUploadWaitsWhileABuildChanges()
    {
        await using var host = await CommandHost.StartAsync();
        host.Hub.AddBuild("CONTAINER", "registry.example.com/shop", "1", active: false);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host.Client, "POST", "api/v1/links", "x", Links)).Status);
        var turn = await host.Services.GetRequiredService<SbomReceiver>().WaitForUploadsAsync(Token);

        // Both wait for the turn, so neither can come between the two steps of the other one
        var round = Task.Run(() => host.Services.GetRequiredService<Links.LinkWorker>().RunOnceAsync(Token), Token);
        var upload = Task.Run(() => SendAsync(host.Client, "POST", UploadAddress, "x", Sbom), Token);
        await Task.Delay(TimeSpan.FromSeconds(1), Token);
        Assert.False(upload.IsCompleted || round.IsCompleted);
        Assert.False(host.Hub.Server.Projects.Single()["active"]!.GetValue<bool>());

        turn.Dispose();
        await round.WaitAsync(TimeSpan.FromSeconds(30), Token);
        Assert.Equal(HttpStatusCode.Accepted, (await upload.WaitAsync(TimeSpan.FromSeconds(30), Token)).Status);
        Assert.Contains(host.Hub.Server.Projects, x => (x["name"]!.GetValue<string>() == "registry.example.com/shop") && x["active"]!.GetValue<bool>());
    }

    [Fact]
    public async Task ASlowSenderDoesNotKeepTheOthersWaiting()
    {
        await using var host = await CommandHost.StartAsync();
        var gate = new TaskCompletionSource();
        var slow = Enumerable.Range(0, 3).Select(async _ =>
        {
            using var request = CreateRequest("POST", UploadAddress, "x");
            request.Content = new SlowContent(Encoding.UTF8.GetBytes(Sbom), gate.Task);
            using var response = await host.Client.SendAsync(request, Token);
            return response.StatusCode;
        }).ToList();
        await Task.Delay(TimeSpan.FromMilliseconds(500), Token);

        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(host.Client, "POST", UploadAddress, "x", Sbom).WaitAsync(TimeSpan.FromSeconds(10), Token)).Status);

        gate.SetResult();
        Assert.All(await Task.WhenAll(slow), x => Assert.Equal(HttpStatusCode.Accepted, x));
    }

    [Fact]
    public async Task AnUnknownUploadIsNotFound()
    {
        await using var host = await CommandHost.StartAsync();
        SetStates(host, (string?)null);

        var (status, body) = await SendAsync(host.Client, "GET", $"{ImportAddress}?wait=30", "x").WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.NotEmpty(GetReason(body));
    }

    [Theory]
    [InlineData("", "Running")]
    [InlineData("?wait=0", "Running")]
    [InlineData("?wait=30", "Completed")]
    public async Task TheAnswerWaitsForTheEndOfTheImportOnlyWhenAsked(string query, string expected)
    {
        await using var host = await CommandHost.StartAsync();
        SetStates(host, "RUNNING", "COMPLETED");

        var (status, body) = await SendAsync(host.Client, "GET", ImportAddress + query, "x").WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(expected, JsonNode.Parse(body)!["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task AWaitEndsAlthoughTheImportGoesOn()
    {
        await using var host = await CommandHost.StartAsync();
        SetStates(host, "RUNNING");

        var (status, body) = await SendAsync(host.Client, "GET", $"{ImportAddress}?wait=1", "x").WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Running", JsonNode.Parse(body)!["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task AWaitDoesNotKeepTheHubFromStopping()
    {
        await using var host = await CommandHost.StartAsync();
        SetStates(host, "RUNNING");
        var waiting = SendAsync(host.Client, "GET", $"{ImportAddress}?wait=30", "x");
        while (host.Hub.Paths.IsEmpty)
        {
            await Task.Delay(20, Token);
        }

        await host.StopAsync().WaitAsync(TimeSpan.FromSeconds(10), Token);

        var (status, body) = await waiting;
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Running", JsonNode.Parse(body)!["state"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("31")]
    [InlineData("long")]
    public async Task AWaitThatIsTooLongOrNoNumberIsRefused(string wait)
    {
        await using var host = await CommandHost.StartAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(host.Client, "GET", $"{ImportAddress}?wait={wait}", "x")).Status);
        Assert.Empty(host.Hub.Paths);
    }

    [Fact]
    public async Task ARequestThatIsTooLargeIsRefused()
    {
        await using var host = await CommandHost.StartAsync();
        using var request = CreateRequest("POST", UploadAddress, "x");
        request.Content = new ByteArrayContent(new byte[30_000_001]);
        // Otherwise the hub closes the connection while the content is still sent. Without a long time to wait, a slow computer sends it too
        request.Headers.ExpectContinue = true;
        using var handler = new SocketsHttpHandler { Expect100ContinueTimeout = TimeSpan.FromMinutes(1) };
        using var client = new HttpClient(handler) { BaseAddress = host.Client.BaseAddress };

        using var response = await client.SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Empty(host.Hub.Paths);
    }

    [Theory]
    [InlineData("gzip", HttpStatusCode.BadRequest)]
    [InlineData("br", HttpStatusCode.UnsupportedMediaType)]
    public async Task ACompressionThatIsWrongIsRefused(string encoding, HttpStatusCode expected)
    {
        await using var host = await CommandHost.StartAsync();

        Assert.Equal(expected, (await SendAsync(host.Client, "POST", UploadAddress, "x", Encoding.UTF8.GetBytes(Sbom), encoding)).Status);
        Assert.Empty(host.Hub.Paths);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("""{ "place": null, "paths": ["bundles/a/1"] }""")]
    [InlineData("""{ "place": "environments/test", "paths": null }""")]
    [InlineData("""{ "place": "environments/test", "paths": [] }""")]
    [InlineData("""{ "place": "environments/test", "paths": [null] }""")]
    [InlineData("""{ "place": "environments/test", "file": {} }""")]
    public async Task ALinkThatIsNotCompleteChangesNothing(string content)
    {
        await using var host = await CommandHost.StartAsync();

        var (status, body) = await SendAsync(host.Client, "POST", "api/v1/links", "x", content);

        Assert.True(status == HttpStatusCode.BadRequest, $"{status} {body}");
        Assert.NotEmpty(GetReason(body));
        Assert.Empty(host.Hub.Paths);
    }

    [Theory]
    [InlineData("environments/test", "environments/")]
    [InlineData("environments/test", "bundles/test/1")]
    [InlineData("environments/test", "environments/other")]
    [InlineData("environments/test", "clusters/test")]
    [InlineData("environments/test", "environments/ ")]
    [InlineData("\"paths\": []", "\"paths\": [\"bundles/a/1\"]")]
    [InlineData("\"version\": \"1\"", "\"version\": \"\"")]
    [InlineData("\"version\": \"1\"", "\"version\": \"1\\u0000\"")]
    [InlineData("\"version\": \"1\"", "\"version\": \"\\ud800\"")]
    [InlineData("\"containers\": [{", "\"containers\": [null, {")]
    public async Task ALinkThatTheCommandWouldNotSendIsRefused(string part, string replacement)
    {
        await using var host = await CommandHost.StartAsync();
        Assert.Contains(part, Links, StringComparison.Ordinal);

        var (status, body) = await SendAsync(host.Client, "POST", "api/v1/links", "x", Links.Replace(part, replacement, StringComparison.Ordinal));

        Assert.True(status == HttpStatusCode.BadRequest, $"{status} {body}");
        Assert.Empty(host.Hub.Paths);
    }

    [Theory]
    [InlineData("api/v1/affected")]
    [InlineData("api/v1/affected?number=%20")]
    public async Task ASearchNeedsANumber(string address)
    {
        await using var host = await CommandHost.StartAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(host.Client, "GET", address, "x")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(host.Client, "GET", $"api/v1/affected?number={new string('1', 201)}", "x")).Status);
        Assert.Empty(host.Hub.Paths);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Forbidden, HttpStatusCode.FailedDependency)]
    public async Task AFailureTellsWhetherToTryAgainAndNothingSecret(HttpStatusCode answer, HttpStatusCode expected)
    {
        await using var host = await CommandHost.StartAsync();
        host.Hub.Override = _ => FakeHub.Refuse(answer, $"{SourcePlugin.SourceKey} was sent to {SourcePlugin.SourceAddress}");

        foreach (var (method, address, content) in new[] { ("POST", UploadAddress, Sbom), ("GET", $"api/v1/uploads/{Guid.NewGuid()}", null), ("POST", "api/v1/links", Links), ("GET", "api/v1/affected?number=CVE-2026-1", null) })
        {
            var (status, body) = await SendAsync(host.Client, method, address, "x", content);

            Assert.True(status == expected, $"{method} {address}: {status} {body}");
            AssertHasNoSecret(host, body);
        }
    }

    [Fact]
    public async Task ARefusedSbomHasItsReasonAndNothingSecret()
    {
        await using var host = await CommandHost.StartAsync();
        host.Hub.Override = _ => FakeHub.Refuse(HttpStatusCode.BadRequest, $"The schema is wrong. {SourcePlugin.SourceKey} was sent to {SourcePlugin.SourceAddress}");

        var (status, body) = await SendAsync(host.Client, "POST", UploadAddress, "x", Sbom);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Contains("The schema is wrong", GetReason(body), StringComparison.Ordinal);
        AssertHasNoSecret(host, body);
    }

    [Fact]
    public async Task APluginThatIsDownIsAFailureThatCanPass()
    {
        await using var host = await CommandHost.StartAsync();
        await host.Plugin.StopAsync();

        foreach (var (method, address, content) in new[] { ("POST", UploadAddress, Sbom), ("GET", $"api/v1/uploads/{Guid.NewGuid()}", null), ("POST", "api/v1/links", Links), ("GET", "api/v1/affected?number=CVE-2026-1", null) })
        {
            var (status, body) = await SendAsync(host.Client, method, address, "x", content);

            Assert.True(status == HttpStatusCode.ServiceUnavailable, $"{method} {address}: {status} {body}");
            Assert.DoesNotContain(new Uri(host.Plugin.Address).Authority, body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ASearchWithoutTheAnswerOfOnePluginIsNoResult()
    {
        await using var other = new InventedPlugin { FailsAfter = 0 };
        await other.StartAsync();
        await using var host = await CommandHost.StartAsync(other.Address);
        host.Hub.Vulnerabilities["NVD/CVE-2026-1"] = ([], [host.Hub.AddBuild("APPLICATION", "shop", "1")]);

        var (status, body) = await SendAsync(host.Client, "GET", "api/v1/affected?number=CVE-2026-1", "x");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Contains("The scanner has a pause", GetReason(body), StringComparison.Ordinal);

        other.FailsAfter = null;
        other.Affected = new AffectedBuilds { IsKnown = true, Numbers = { "CVE-2026-1", "GHSA-aaaa-bbbb-cccc" }, BuildIds = { FakeHub.GetId(host.Hub.AddBuild("APPLICATION", "desk", "1")).ToString() } };
        (status, body) = await SendAsync(host.Client, "GET", "api/v1/affected?number=CVE-2026-1", "x");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["desk:1", "shop:1"], JsonNode.Parse(body)!["builds"]!.AsArray().Select(x => x!["build"]!.GetValue<string>()));
        Assert.Equal(["CVE-2026-1", "GHSA-aaaa-bbbb-cccc"], JsonNode.Parse(body)!["names"]!.AsArray().Select(x => x!.GetValue<string>()));
    }

    /// <summary>The kept answer for the pages is still valid.</summary>
    [Fact]
    public async Task TheCommandsUseTheBuildsAsTheyAreNow()
    {
        await using var host = await CommandHost.StartAsync();
        await host.Client.GetAsync(new Uri("api/overview", UriKind.Relative), Token);
        var shop = host.Hub.AddBuild("CONTAINER", "registry.example.com/shop", "1");
        host.Hub.Vulnerabilities["NVD/CVE-2026-1"] = ([], [shop]);

        var (_, linked) = await SendAsync(host.Client, "POST", "api/v1/links", "x", Links);
        var (_, affected) = await SendAsync(host.Client, "GET", "api/v1/affected?number=CVE-2026-1", "x");

        Assert.Empty(JsonNode.Parse(linked)!["notChecked"]!.AsArray());
        Assert.Equal("test", Assert.Single(Assert.Single(JsonNode.Parse(affected)!["builds"]!.AsArray())!["environments"]!.AsArray())!.GetValue<string>());
    }

    [Fact]
    public async Task ASearchNamesThePluginsThatItMayNotAsk()
    {
        await using var other = new InventedPlugin();
        other.Description.SendsNamesOutside = true;
        await other.StartAsync();
        await using var host = await CommandHost.StartAsync(other.Address);

        var (status, body) = await SendAsync(host.Client, "GET", "api/v1/affected?number=CVE-2026-1", "x");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(other.Description.Name, Assert.Single(JsonNode.Parse(body)!["notAsked"]!.AsArray())!.GetValue<string>());

        other.Description.SendsNamesOutside = false;
        other.Description.Id = "dependency-track";
        (status, body) = await SendAsync(host.Client, "GET", "api/v1/affected?number=CVE-2026-1", "x");
        Assert.Equal(HttpStatusCode.FailedDependency, status);
        Assert.Contains("same id", GetReason(body), StringComparison.Ordinal);
    }

    private static void SetStates(CommandHost host, params string?[] states)
    {
        host.Hub.Server.ImportStates.Clear();
        foreach (var state in states)
        {
            host.Hub.Server.ImportStates.Enqueue(state);
        }
    }

    private static void AssertHasNoSecret(CommandHost host, string body)
    {
        Assert.DoesNotContain(SourcePlugin.SourceKey, body, StringComparison.Ordinal);
        Assert.DoesNotContain(new Uri(SourcePlugin.SourceAddress).Host, body, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Lines, x => x.Contains(SourcePlugin.SourceKey, StringComparison.Ordinal) || x.Contains(SourcePlugin.Key, StringComparison.Ordinal));
    }

    private static string GetReason(string body) => JsonNode.Parse(body)!["reason"]!.GetValue<string>();

    private static async Task<IReadOnlyList<string>> ReadAuditAsync(Visitor administrator) =>
        [.. (await administrator.GetAsync<AuditPage>("GET", "api/audit")).Lines.Reverse().Select(x => $"{x.Actor}: {x.Action} {x.Subject}")];

    private static Task<KeyCreated> CreateKeyAsync(Visitor administrator, KeyPurpose purpose) =>
        administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest($"pipeline {purpose}", purpose, new DateOnly(2026, 6, 1)));

    private static Task<(HttpStatusCode Status, string Body)> SendAsync(HttpClient client, string method, string address, string? key, string? content = null) =>
        SendAsync(client, method, address, key, content == null ? null : Encoding.UTF8.GetBytes(content), null);

    private static async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpClient client, string method, string address, string? key, byte[]? content, string? encoding)
    {
        using var request = CreateRequest(method, address, key);
        if (content != null)
        {
            request.Content = new ByteArrayContent(content);
            request.Content.Headers.ContentType = new("application/json");
            if (encoding != null)
            {
                request.Content.Headers.ContentEncoding.Add(encoding);
            }
        }

        using var response = await client.SendAsync(request, Token);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Token));
    }

    private static HttpRequestMessage CreateRequest(string method, string address, string? key)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), new Uri(address, UriKind.Relative));
        // Also without a key, so the answer is about the key and not about this
        request.Headers.Add(SignIn.SignInApi.RequestHeader, "1");
        if (key != null)
        {
            request.Headers.Add("Authorization", $"Bearer {key}");
        }

        return request;
    }

    private sealed class SlowContent(byte[] content, Task gate) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(content.AsMemory(0, 10), Token);
            await stream.FlushAsync(Token);
            await gate;
            await stream.WriteAsync(content.AsMemory(10), Token);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
