using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Collector.Clusters;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Tests;
using Yextly.Vardhall.Collector.Uploads;
using Yextly.Vardhall.Collector.Vulnerabilities;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;
using EnvironmentFile = Yextly.Vardhall.Collector.Tests.EnvironmentFile;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>The SBOM of a VM through the hub and the plugin, up to a fake Dependency-Track.</summary>
public sealed class VmTests : IAsyncLifetime
{
    private const string Later = "2026-01-01T11:00:00Z";

    private readonly TemporaryFolder _folder = new();
    private readonly StringWriter _output = new() { NewLine = "\n" };
    private readonly StringWriter _error = new() { NewLine = "\n" };
    private CommandHost _host = null!;

    private FakeHub Hub => _host.Hub;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _host = await CommandHost.StartAsync();

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        await _output.DisposeAsync();
        await _error.DisposeAsync();
        _folder.Dispose();
    }

    [Fact]
    public async Task ANewSbomReplacesTheOneBefore()
    {
        await UploadAsync(VmFile.Create());
        Assert.Equal("Uploaded web-01, vm, 2 components\nvms/web-01 has only this SBOM now. The next upload replaces it. It counts by itself until 2026-01-31, and longer while something has it or runs on it\n", _output.ToString());
        // Another release is no other VM, and neither is another spelling
        await UploadAsync(VmFile.Create(time: Later, release: "26.04"), "WEB-01");

        var project = Assert.Single(Hub.Server.Projects);
        Assert.Equal(("web-01", "DEVICE", false), (project["name"]!.GetValue<string>(), project["classifier"]!.GetValue<string>(), project["isLatest"]!.GetValue<bool>()));
        Assert.Equal(2, Hub.Server.Uploads.Count);
        Assert.Equal("vms/web-01\n", await ShowAsync("vms/web-01"));
        Assert.Equal("vms/web-01\n", await ShowAsync("vms/"));
    }

    [Fact]
    public async Task AnOlderSbomIsRefused()
    {
        await UploadAsync(VmFile.Create(time: Later));

        await RefuseAsync("The SBOM is from 2026-01-01 10:00:00 UTC, and a newer one, from 2026-01-01 11:00:00 UTC, was uploaded before. Nothing was changed.", VmFile.Create());
        Assert.Single(Hub.Server.Uploads);

        // The same one again, as after a failure, and one for another VM
        await UploadAsync(VmFile.Create(time: Later));
        await UploadAsync(VmFile.Create(), "web-02");

        // Somebody deleted it, so nothing is replaced
        Hub.Server.Projects.RemoveAt(0);
        await UploadAsync(VmFile.Create());
    }

    [Fact]
    public async Task AnSbomFromTheFutureIsRefused()
    {
        await RefuseAsync("The SBOM is from the future, 2026-01-01 13:00:01 UTC", VmFile.Create(time: "2026-01-01T14:00:01+01:00"));
        Assert.Empty(Hub.Server.Uploads);

        await UploadAsync(VmFile.Create(time: "2026-01-01T14:00:00+01:00"));
    }

    [Fact]
    public async Task WhatWasNotAcceptedDoesNotCount()
    {
        Hub.Override = x => x.RequestUri!.AbsolutePath.EndsWith("/v1/bom", StringComparison.Ordinal) ? FakeHub.Refuse(System.Net.HttpStatusCode.BadRequest) : null;
        await RefuseAsync("web-01", VmFile.Create(time: Later));
        Hub.Override = _ => null;
        await UploadAsync(VmFile.Create());

        // Also when there was one before
        Hub.Override = x => x.RequestUri!.AbsolutePath.EndsWith("/v1/bom", StringComparison.Ordinal) ? FakeHub.Refuse(System.Net.HttpStatusCode.BadRequest) : null;
        await RefuseAsync("web-01", VmFile.Create(time: Later));
        Hub.Override = _ => null;
        await UploadAsync(VmFile.Create(time: "2026-01-01T10:30:00Z"));
        await RefuseAsync("a newer one, from 2026-01-01 10:30:00 UTC", VmFile.Create());
    }

    /// <summary>The answer was lost, so it can be there.</summary>
    [Fact]
    public async Task AnUploadWithoutAnAnswerCountsAsTheLastOne()
    {
        await UploadAsync(VmFile.Create());
        Hub.Override = x => x.RequestUri!.AbsolutePath.EndsWith("/v1/bom", StringComparison.Ordinal) ? FakeHub.Refuse(System.Net.HttpStatusCode.ServiceUnavailable) : null;
        await RefuseAsync("The SBOM may have been stored. Upload it again.", VmFile.Create(time: Later));
        Hub.Override = _ => null;

        await RefuseAsync("a newer one, from 2026-01-01 11:00:00 UTC, was uploaded before", VmFile.Create(time: "2026-01-01T10:30:00Z"));
        Assert.Single(Hub.Server.Uploads);
        await UploadAsync(VmFile.Create(time: Later));
    }

    [Fact]
    public async Task ASecondUploadForTheSameVmDoesNotWait()
    {
        var gate = new TaskCompletionSource();
        using var client = new HttpClient { BaseAddress = _host.Client.BaseAddress };
        Task<UploadReceipt> SendAsync(string time) => new VardhallClient(client, client.BaseAddress!, "invented-key").UploadAsync(SbomUpload.Create(Encoding.UTF8.GetBytes(VmFile.Create(time: time)), "web-01", null, false, null, isVm: true), Token);
        Hub.Slow = ("/v1/bom", gate.Task);
        var first = SendAsync(Later);
        await Task.Delay(TimeSpan.FromSeconds(2), Token);

        var refusal = await Assert.ThrowsAsync<HubException>(() => SendAsync("2026-01-01T11:30:00Z").WaitAsync(TimeSpan.FromSeconds(10), Token));
        Assert.True(refusal.CanPassByItself);
        Assert.Contains("Another SBOM for this VM is being uploaded", refusal.Message, StringComparison.Ordinal);
        gate.SetResult();
        await first;
        await SendAsync("2026-01-01T11:30:00Z");

        Assert.Equal(2, Hub.Server.Uploads.Count);
    }

    /// <summary>The page has no earlier build to compare with, so the upload says it.</summary>
    [Fact]
    public async Task AMuchShorterSbomIsSaid()
    {
        const string Warning = "This SBOM can be incomplete. It has 2 different components, and an earlier one had 11.";
        string[] usual = [.. Enumerable.Range(0, 10).Select(x => $"package-{x}")];
        var minute = 0;
        async Task<string> SendAsync(params string[] packages)
        {
            _output.GetStringBuilder().Clear();
            await UploadAsync(VmFile.Create(time: $"2026-01-01T10:{minute:00}:00Z", packages: packages));
            return _output.ToString();
        }

        Assert.DoesNotContain("incomplete", await SendAsync(usual), StringComparison.Ordinal);
        minute++;
        Assert.DoesNotContain("incomplete", await SendAsync(usual[..6]), StringComparison.Ordinal);
        minute++;
        await SendAsync(usual);
        // What is broken stays broken, and after five times it is no mistake
        for (var i = 0; i < 5; i++)
        {
            minute++;
            Assert.Contains(Warning, await SendAsync("openssl"), StringComparison.Ordinal);
            // A repeated upload counts once
            Assert.Contains(Warning, await SendAsync("openssl"), StringComparison.Ordinal);
        }

        minute++;
        Assert.DoesNotContain("incomplete", await SendAsync("openssl"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANewerSbomThatWasNotImportedIsNotCalledStored()
    {
        await UploadAsync(VmFile.Create());
        Hub.Server.ImportStates.Clear();
        Hub.Server.ImportStates.Enqueue("FAILED");
        await RefuseAsync("could not import it", VmFile.Create(time: Later));

        await RefuseAsync("a newer one, from 2026-01-01 11:00:00 UTC, was uploaded before", VmFile.Create(time: "2026-01-01T10:30:00Z"));
    }

    [Fact]
    public async Task AnInactiveVmIsCheckedAgain()
    {
        await UploadAsync(VmFile.Create());
        Hub.Server.Projects[0]["active"] = false;

        await UploadAsync(VmFile.Create(time: Later));
        await _host.Services.GetRequiredService<LinkWorker>().RunOnceAsync(Token);

        Assert.True(Hub.Server.Projects[0]["active"]!.GetValue<bool>());
    }

    [Fact]
    public async Task AnOldDeviceIsNotTheSbomOfAVm()
    {
        Hub.AddBuild("DEVICE", "web-01", "22.04");
        await UploadAsync(VmFile.Create(time: Later));
        Hub.Server.Projects.RemoveAt(1);

        await UploadAsync(VmFile.Create());
    }

    /// <summary>They had the same name before Vardhall knew VMs, and their reports go on.</summary>
    [Fact]
    public async Task WhatIsThereAlreadyKeepsItsName()
    {
        _host.Time.Now = EnvironmentFile.Now;
        var time = EnvironmentFile.Now.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0");
        await LinkAsync("environments/web-01", $"containers/{EnvironmentFile.Shop}/2.0");
        await LinkAsync("environments/test", "clusters/web-02");
        Hub.AddBuild("DEVICE", "web-01", "22.04");
        Hub.AddBuild("DEVICE", "web-02", "22.04");
        Hub.AddBuild("DEVICE", "web-03", "22.04");

        await LinkAsync("environments/web-01", $"containers/{EnvironmentFile.Shop}/2.0");
        await LinkAsync("environments/test", "clusters/web-02");
        await UploadAsync(CreateCluster(), "web-02", "1.33.4", isVm: false);
        Assert.Equal(LinkCommand.Failed, await RunLinkAsync("environments/web-03", $"containers/{EnvironmentFile.Shop}/2.0"));
        await RefuseAsync("environments/web-01 is there already", VmFile.Create(time: time));

        Hub.AddBuild("DEVICE", "web-01", "(vm)");
        await UploadAsync(VmFile.Create(time: time));
    }

    [Fact]
    public async Task WithoutVmsAClusterNeedsNoOtherBuild()
    {
        var bundle = Hub.Server.AddBundle("contoso-suite", "7.1", (EnvironmentFile.Shop, "2.0", []));
        Hub.Override = x => x.RequestUri!.AbsolutePath.Contains(FakeHub.GetId(bundle).ToString(), StringComparison.Ordinal) ? FakeHub.Refuse(System.Net.HttpStatusCode.Forbidden) : null;

        await UploadAsync(CreateCluster(), "cluster-1", "1.33.4", isVm: false);
        Assert.DoesNotContain(Hub.Paths, x => x.StartsWith("/v1/project?", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AVmIsNoApplicationWithTheSameName()
    {
        await UploadAsync(VmFile.Create());
        var vm = Hub.Server.Projects.Single();
        var application = Hub.AddBuild("APPLICATION", "web-01", "1");
        foreach (var project in new[] { vm, application })
        {
            Hub.Server.Components.TryAdd(FakeHub.GetId(project), []);
            Hub.AddFinding(project, Hub.AddComponent(project, "Quill", "1.0", "pkg:nuget/Quill@1.0"), "CVE-2026-1");
        }

        Hub.Vulnerabilities["NVD/CVE-2026-1"] = ([], [vm, application]);

        Assert.Equal("applications/web-01/1\n", await ShowAsync("applications/web-01/1"));
        Assert.Equal("vms/web-01\n", await ShowAsync("vms/web-01"));
        _output.GetStringBuilder().Clear();
        Assert.Equal(AffectedCommand.Done, await AffectedCommand.RunAsync(_host.CreateClient(), "CVE-2026-1", _output, _error, Token));
        Assert.Contains("web-01:1", _output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("(vm)", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("web-01: in no known environment\n", _output.ToString(), StringComparison.Ordinal);
    }

    /// <summary>It was uploaded before Vardhall knew VMs.</summary>
    [Fact]
    public async Task ADeviceWithAVersionIsOneVmWithTheNewEntry()
    {
        Hub.AddBuild("DEVICE", "web-01", "22.04");
        Assert.Equal("vms/web-01\n", await ShowAsync("vms/web-01"));

        await UploadAsync(VmFile.Create());

        Assert.Equal(2, Hub.Server.Projects.Count);
        Assert.Equal("vms/web-01\n", await ShowAsync("vms/"));
    }

    [Fact]
    public async Task AnEntryWithoutAnSbomIsAVmToo()
    {
        var entry = Hub.AddBuild("DEVICE", "web-01", "(vm)");
        entry.Remove("classifier");
        entry.Remove("lastBomImport");

        Assert.StartsWith("vms/web-01", await ShowAsync("vms/web-01"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEnvironmentAClusterAndAVmNeverShareAName()
    {
        _host.Time.Now = EnvironmentFile.Now;
        Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0");
        var time = EnvironmentFile.Now.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        await LinkAsync("environments/contoso/test", "clusters/cluster-1");
        Hub.AddBuild("PLATFORM", "Cluster-2", "1.33.4")["purl"] = "pkg:k8s/k8s.io%2Fkubernetes@1.33.4";
        await UploadAsync(VmFile.Create(time: time));

        await RefuseAsync("environments/contoso/test is there already, so vms/contoso/test cannot be.", VmFile.Create(time: time), "Contoso/Test");
        await RefuseAsync("clusters/cluster-1 is there already, so vms/cluster-1 cannot be.", VmFile.Create(time: time), "cluster-1");
        await RefuseAsync("clusters/Cluster-2 is there already, so vms/cluster-2 cannot be.", VmFile.Create(time: time), "cluster-2");
        await RefuseAsync("vms/web-01 is there already, so clusters/web-01 cannot be.", CreateCluster(), "Web-01", "1.33.4", isVm: false);
        // Without any SBOM
        await LinkAsync("environments/contoso/test", "vms/Web-02");
        await LinkAsync("vms/web-03", $"containers/{EnvironmentFile.Shop}/2.0");
        await RefuseAsync("vms/Web-02 is there already, so clusters/web-02 cannot be.", CreateCluster(), "WEB-02", "1.33.4", isVm: false);
        await RefuseAsync("vms/web-03 is there already, so clusters/web-03 cannot be.", CreateCluster(), "Web-03", "1.33.4", isVm: false);
        foreach (var place in new[] { "environments/web-01", "clusters/Web-01" })
        {
            _error.GetStringBuilder().Clear();
            Assert.Equal(LinkCommand.Failed, await RunLinkAsync(place, $"containers/{EnvironmentFile.Shop}/2.0"));
            Assert.Contains("vms/web-01 is there already", _error.ToString(), StringComparison.Ordinal);
        }

        _error.GetStringBuilder().Clear();
        Assert.Equal(LinkCommand.Failed, await RunLinkAsync("environments/other", "clusters/web-01"));
        Assert.Contains("vms/web-01 is there already", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheDatabaseKeepsTheTimeAndTwoAtOnceLeaveTheNewerOne()
    {
        await using var host = await SignInHost.StartAsync();
        var (administrator, _) = await host.SignInFirstAsync();
        var key = (await administrator.GetAsync<KeyCreated>("POST", "api/keys", new KeyRequest("tests", KeyPurpose.Upload, new DateOnly(2026, 6, 1)))).Key;
        Task SendAsync(string content) => new VardhallClient(host.Client, host.Client.BaseAddress!, key).UploadAsync(SbomUpload.Create(Encoding.UTF8.GetBytes(content), "web-01", null, false, null, isVm: true), Token);

        await SendAsync(VmFile.Create(time: "2026-01-01T12:00:00+01:00"));
        var audit = Assert.Single((await administrator.GetAsync<AuditPage>("GET", "api/audit")).Lines, x => x.Subject?.Contains("web-01", StringComparison.Ordinal) == true);
        Assert.Equal("web-01", audit.Subject);
        await host.RestartAsync();
        Assert.Contains("a newer one, from", (await Assert.ThrowsAsync<HubException>(() => SendAsync(VmFile.Create()))).Message, StringComparison.Ordinal);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(async x =>
        {
            while (true)
            {
                try
                {
                    await SendAsync(VmFile.Create(time: $"2026-01-01T11:3{x}:00Z", packages: $"package-{x}"));
                    return;
                }
                catch (HubException ex) when (ex.CanPassByItself)
                {
                    Assert.Contains("Another SBOM for this VM", ex.Message, StringComparison.Ordinal);
                    await Task.Delay(20, Token);
                }
                catch (HubException ex)
                {
                    Assert.Contains("a newer one, from", ex.Message, StringComparison.Ordinal);
                    return;
                }
            }
        }));
        Assert.Contains("package-7", Encoding.UTF8.GetString(host.Hub.Server.Uploads[^1]), StringComparison.Ordinal);
        Assert.Single(host.Hub.Server.Projects);

        // While one is on its way, no transaction is open and the next one is not kept waiting
        var gate = new TaskCompletionSource();
        host.Hub.Slow = ("/v1/bom", gate.Task);
        var slow = SendAsync(VmFile.Create(time: "2026-01-01T11:41:00Z"));
        await WaitAsync(async () => await host.Database.ReadAsync<long>("SELECT count(*) FROM vms WHERE \"SbomCreatedAt\" = '2026-01-01T11:41:00Z'") == 1);
        Assert.Equal(0L, await host.Database.ReadAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND state LIKE 'idle in transaction%'"));
        Assert.Contains("Another SBOM for this VM", (await Assert.ThrowsAsync<HubException>(() => SendAsync(VmFile.Create(time: "2026-01-01T11:42:00Z")).WaitAsync(TimeSpan.FromSeconds(20), Token))).Message, StringComparison.Ordinal);
        gate.SetResult();
        await slow;
        await SendAsync(VmFile.Create(time: "2026-01-01T11:42:00Z"));

        await host.UseAsync(x => x.GetRequiredService<VardhallDbContext>().Database.ExecuteSqlRawAsync("ALTER TABLE vms RENAME TO other", Token));
        Assert.Contains("Upload it again.", (await Assert.ThrowsAsync<HubException>(() => SendAsync(VmFile.Create(time: "2026-01-01T11:50:00Z")))).Message, StringComparison.Ordinal);
    }

    /// <summary>An older version of Vardhall cannot tell it from one about an application.</summary>
    [Fact]
    public async Task TheWayBackTakesTheDecisionsAboutVmsAway()
    {
        await using var host = await SignInHost.StartAsync();
        await host.Database.ReadAsync<int>("""
            INSERT INTO decisions ("Id", "Vulnerability", "Component", "Kind", "Scope", "Product", "IsContainer", "IsCluster", "IsVm", "WasExploited", "Reason", "MadeBy", "MadeAt")
            SELECT gen_random_uuid(), 'CVE-2026-1', 'pkg:nuget/Quill@1.0', 'NotAffected', 'Product', 'web-01', false, false, is_vm, false, 'x', 'x', now() FROM unnest(ARRAY[true, false]) AS is_vm;
            INSERT INTO places ("Id", "Kind", "Name", "IsKindKnown") SELECT gen_random_uuid(), kind, lower(kind), true FROM unnest(ARRAY['Vm', 'Environment']) AS kind;
            INSERT INTO links ("Id", "PlaceId", "Kind", "Name", "Version", "RenewedAt", "RenewedBy", "EndsAt")
            SELECT gen_random_uuid(), p."Id", x.kind, x.name, x.version, now(), 'x', now() FROM places AS p, (VALUES ('Vm', 'web-01', NULL), ('Vm', 'router', '1.0'), ('Vm', 'camera', '1'), ('Application', 'Camera', '1')) AS x (kind, name, version);
            INSERT INTO builds ("Kind", "Key", "Version", "Name", "EndsAt", "RenewedAt", "RenewedBy", "RetiredAt", "RetiredBy")
            SELECT kind, 'CAMERA', version, 'camera', now(), now(), 'Vardhall', retired, 'Vardhall' FROM (VALUES ('Vm', '1', now()), ('Vm', '2', now()), ('Application', '2', NULL)) AS x (kind, version, retired);
            SELECT 1
            """);

        await host.UseAsync(x => x.GetRequiredService<VardhallDbContext>().GetService<IMigrator>().MigrateAsync("20261230070000_Retirements", Token));

        Assert.Equal(1L, await host.Database.ReadAsync<long>("SELECT count(*) FROM decisions"));
        Assert.Equal(2L, await host.Database.ReadAsync<long>("SELECT count(*) FROM builds WHERE \"RetiredAt\" IS NOT NULL"));
        // It knew the old devices as applications
        Assert.Equal("Application 1, Application 2", await host.Database.ReadAsync<string>("SELECT string_agg(\"Kind\" || ' ' || \"Version\", ', ' ORDER BY \"Version\") FROM builds"));
        // It cannot read where a VM is, or what runs on it
        Assert.Equal("Environment Application Camera 1, Environment Application router 1.0", await host.Database.ReadAsync<string>("SELECT string_agg(concat_ws(' ', p.\"Kind\", l.\"Kind\", l.\"Name\", l.\"Version\"), ', ' ORDER BY upper(l.\"Name\")) FROM places AS p JOIN links AS l ON l.\"PlaceId\" = p.\"Id\""));
        Assert.Equal(1L, await host.Database.ReadAsync<long>("SELECT count(*) FROM places"));
        await host.UseAsync(x => x.GetRequiredService<VardhallDbContext>().GetService<IMigrator>().MigrateAsync(cancellationToken: Token));
        Assert.Equal(0L, await host.Database.ReadAsync<long>("SELECT count(*) FROM decisions WHERE \"IsVm\""));
    }

    private static async Task WaitAsync(Func<Task<bool>> condition)
    {
        var limit = System.Diagnostics.Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(limit.Elapsed < TimeSpan.FromSeconds(30));
            await Task.Delay(50, Token);
        }
    }

    private static string CreateCluster()
    {
        var bom = JsonNode.Parse("""{ "bomFormat": "CycloneDX", "specVersion": "1.6", "metadata": { "component": { "type": "platform", "name": "x", "purl": "pkg:k8s/k8s.io%2Fkubernetes@1.33.4" } }, "components": [{ "type": "library", "name": "a" }] }""")!.AsObject();
        ClusterBomCompleter.AddPublishedNames(bom);
        return bom.ToJsonString();
    }

    private async Task UploadAsync(string content, string name = "web-01", string? version = null, bool isVm = true) =>
        Assert.True(await RunUploadAsync(content, name, version, isVm) == UploadCommand.Done, _error.ToString());

    private async Task RefuseAsync(string expected, string content, string name = "web-01", string? version = null, bool isVm = true)
    {
        _error.GetStringBuilder().Clear();
        Assert.Equal(UploadCommand.Failed, await RunUploadAsync(content, name, version, isVm));
        Assert.Contains(expected, _error.ToString(), StringComparison.Ordinal);
    }

    private Task<int> RunUploadAsync(string content, string name, string? version, bool isVm)
    {
        _folder.Write("sbom.json", content);
        return UploadCommand.RunAsync(_host.CreateClient(), new FileInfo(_folder.GetPath("sbom.json")), name, version, false, null, [], (_, _) => Task.CompletedTask, _output, _error, Token, isVm);
    }

    private async Task LinkAsync(string place, string path) => Assert.True(await RunLinkAsync(place, path) != LinkCommand.Failed, _error.ToString());

    private Task<int> RunLinkAsync(string place, string path) => LinkCommand.RunAsync(_host.CreateClient(), place, [path], null, null, false, _output, _error, Token);

    private async Task<string> ShowAsync(string path)
    {
        _output.GetStringBuilder().Clear();
        Assert.True(await ListCommand.RunAsync(_host.CreateClient(), path, false, _output, _error, Token) == ListCommand.Done, _error.ToString());
        return TreeText.RemoveTimes(_output.ToString());
    }
}
