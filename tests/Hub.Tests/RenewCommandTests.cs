using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Collector.Connection;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Collector.Environments;
using Yextly.Vardhall.Collector.Tests;
using Yextly.Vardhall.Hub.Links;
using Yextly.Vardhall.Hub.Reading;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>"vardhall renew" through the hub and the plugin, up to a fake Dependency-Track.</summary>
public sealed class RenewCommandTests : IAsyncLifetime
{
    private const string Test = "environments/contoso/test";
    private const string Shop = $"containers/{EnvironmentFile.Shop}/2.0";

    private readonly StringWriter _output = new() { NewLine = "\n" };
    private readonly StringWriter _error = new() { NewLine = "\n" };
    private DateTimeOffset _start;
    private CommandHost _host = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await CommandHost.StartAsync();
        _start = _host.Time.Now;
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        await _output.DisposeAsync();
        await _error.DisposeAsync();
    }

    /// <summary>AC-008 and AC-022 of the specification.</summary>
    [Fact]
    public async Task AnEnvironmentIsRenewedInTime()
    {
        AddBuilds();
        await LinkAsync(Test, "bundles/contoso-suite/7.0", "clusters/cluster-1");
        await LinkAsync("clusters/cluster-1", Shop);
        await PassAsync(29);

        Assert.Equal($"Until {Day(59)}: bundles/contoso-suite/7.0 in {Test}\nUntil {Day(59)}: clusters/cluster-1 in {Test}\n2 renewed, 0 not\n", await RenewAsync("environments/Contoso/test"));
        Assert.Contains("2 renewed, 0 not\n", await RenewAsync(Test), StringComparison.Ordinal);

        var shown = await ShowAsync(Test);
        Assert.Contains($"  bundles/contoso-suite/7.0  (until {Day(59)}, renewed {Day(29)} by Key Tests)\n", shown, StringComparison.Ordinal);
        // What is shared has its own time, and the content none
        Assert.Contains($"  {Shop}  (until {Day(30)}, renewed {Day(0)} by Key Tests)\n", await ShowAsync("clusters/cluster-1"), StringComparison.Ordinal);
        Assert.Contains($"    {Shop}\n", shown, StringComparison.Ordinal);
    }

    /// <summary>AC-025.</summary>
    [Fact]
    public async Task ALongerPinStays()
    {
        AddBuilds();
        Assert.Contains($"Until {Day(90)}: bundles/contoso-suite/7.0\n", await RenewAsync(90, "bundles/contoso-suite/7.0"), StringComparison.Ordinal);
        await PassAsync(7);

        Assert.Contains($"Until {Day(90)}: bundles/contoso-suite/7.0\n", await RenewAsync("bundles/contoso-suite/7.0"), StringComparison.Ordinal);

        Assert.StartsWith($"bundles/contoso-suite/7.0  (until {Day(90)}, renewed {Day(7)} by Key Tests)\n", await ShowAsync("bundles/contoso-suite/7.0"), StringComparison.Ordinal);
        // The bundle holds its container, whose own time is not needed
        Assert.StartsWith($"{Shop}  (until {Day(90)})\n", await ShowAsync(Shop), StringComparison.Ordinal);
        Assert.StartsWith("bundles/contoso-suite/7.1  (stays)\n", await ShowAsync("bundles/contoso-suite/7.1"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AShorterTimeThanTheFirstOneChangesNothingAboutIt()
    {
        AddBuilds();

        // Nothing gave it a time yet
        Assert.Contains($"Until {Day(30)}: bundles/contoso-suite/7.0\n", await RenewAsync(1, "bundles/contoso-suite/7.0"), StringComparison.Ordinal);

        Assert.StartsWith($"bundles/contoso-suite/7.0  (until {Day(30)}, ", await ShowAsync("bundles/contoso-suite/7.0"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALinkCanHaveItsOwnTimeToo()
    {
        AddBuilds();
        Assert.Equal(LinkCommand.Done, await LinkCommand.RunAsync(_host.CreateClient(), Test, [Shop], null, 90, false, _output, _error, Token));
        await LinkAsync(Test, Shop);

        Assert.Contains($"until {Day(90)}", await ShowAsync(Test), StringComparison.Ordinal);
        Assert.Equal(LinkCommand.Failed, await LinkCommand.RunAsync(_host.CreateClient(), Test, [Shop], null, 366, false, _output, _error, Token));
        Assert.Equal("Nothing was changed. The time has to be 1 to 365 days.\n", _error.ToString());
        // What does not run there any more has no time
        await Assert.ThrowsAsync<HubException>(() => _host.CreateClient().LinkAsync(new LinkRequest { Place = Test, Paths = [Shop], Days = 5 }, isLinking: false, Token));
        Assert.Contains($"until {Day(90)}", await ShowAsync(Test), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, "bundles/contoso-suite/7.0", "1 to 365 days")]
    [InlineData(366, "bundles/contoso-suite/7.0", "1 to 365 days")]
    [InlineData(null, "bundles/contoso-suite/9.9", "9.9")]
    [InlineData(null, "bundles/contoso-suite", "bundles/contoso-suite/7.1")]
    [InlineData(null, "bundles/nobody/", "There is nothing in bundles/nobody/.")]
    [InlineData(null, "environments/nowhere", "nowhere")]
    [InlineData(null, "applications/empty/1", "no SBOM")]
    [InlineData(null, "applications/retired/1", "vardhall retire --undo applications/retired/1")]
    [InlineData(null, "clusters/cluster-1", "\"vardhall link\"")]
    [InlineData(null, "", "")]
    public async Task OneWrongPathChangesNothing(int? days, string path, string reason)
    {
        AddBuilds();
        _host.Hub.AddBuild("APPLICATION", "empty", "1")["lastBomImport"] = null;
        _host.Hub.AddBuild("APPLICATION", "retired", "1", tags: "prune");
        _host.Hub.AddBuild("PLATFORM", "cluster-1", "1.34", latest: true)["purl"] = "pkg:k8s/k8s.io%2Fkubernetes@1.34";

        Assert.Equal(LinkCommand.Failed, await RunAsync(days, false, "bundles/contoso-suite/7.0", path));

        Assert.StartsWith("Nothing was changed. ", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains(reason, _error.ToString(), StringComparison.Ordinal);
        Assert.Empty(_output.ToString());
        Assert.DoesNotContain("renewed", await ShowAsync("bundles/contoso-suite/7.0"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFolderNamesWhatItLeavesOut()
    {
        AddBuilds();
        _host.Hub.Server.AddBundle("contoso-suite", "6.0", (EnvironmentFile.Shop, "2.0", []))["active"] = false;
        _host.Hub.AddBuild("APPLICATION", "contoso", "1");

        Assert.Equal(
            $"""
            Until {Day(30)}: bundles/contoso-suite/7.0
            Until {Day(30)}: bundles/contoso-suite/7.1. It stays longer, because something else keeps it
            Not renewed: bundles/contoso-suite/6.0. It is inactive, or its time is over. Name its own path to bring it back.
            2 renewed, 1 not

            """.ReplaceLineEndings("\n"),
            await RenewAsync("bundles/contoso-suite/", "bundles/contoso-suite/7.0"));
    }

    [Fact]
    public async Task AnExactPathBringsAnInactiveBuildBack()
    {
        AddBuilds();
        var old = _host.Hub.Server.AddBundle("contoso-suite", "6.0", (EnvironmentFile.Shop, "1.0", []));
        var shop = _host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "1.0", active: false);
        old["active"] = false;
        await RunWorkerAsync();
        Assert.False(old["active"]!.GetValue<bool>());

        Assert.Contains("1 renewed", await RenewAsync("bundles/contoso-suite/6.0"), StringComparison.Ordinal);
        await RunWorkerAsync();

        Assert.True(old["active"]!.GetValue<bool>());
        Assert.True(shop["active"]!.GetValue<bool>());
    }

    [Fact]
    public async Task WhatIsOverInAnEnvironmentIsNamed()
    {
        AddBuilds();
        await RunWorkerAsync();
        await LinkAsync(Test, "bundles/contoso-suite/7.0");
        await PassAsync(20);
        await LinkAsync(Test, Shop);
        // The worker has to announce it first
        await PassAsync(24);
        await PassAsync(31);

        Assert.Equal(LinkCommand.DoneWithProblems, await RunAsync(null, false, Test));

        Assert.Equal($"Until {Day(61)}: {Shop} in {Test}\n1 renewed, 1 not\n", _output.ToString());
        Assert.Equal($"Attention: not renewed: bundles/contoso-suite/7.0 in {Test}. Its time is over since {Day(30)}. When it still runs there, use \"vardhall link\". Otherwise use \"vardhall unlink\".\n", _error.ToString());
        Assert.Contains($"bundles/contoso-suite/7.0  (over since {Day(30)}, ", await ShowAsync(Test), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADryRunSaysTheSameAndChangesNothing()
    {
        AddBuilds();
        await LinkAsync(Test, Shop);
        await PassAsync(10);
        var before = await ShowAsync(Test);

        Assert.Equal(LinkCommand.Done, await RunAsync(50, true, Test, "bundles/contoso-suite/7.0"));

        Assert.Equal($"Until {Day(60)}: {Shop} in {Test}\nUntil {Day(60)}: bundles/contoso-suite/7.0\n2 renewed, 0 not. Nothing was changed, because this is a dry run\n", _output.ToString());
        Assert.Equal(before, await ShowAsync(Test));
    }

    /// <summary>What was never announced has an end that moves with the clock, so nothing may take that one over.</summary>
    [Theory]
    [InlineData("inactive holder")]
    [InlineData("bundle that only describes")]
    [InlineData("closed in the newest bundle")]
    [InlineData("other case")]
    public async Task WhatNothingHoldsReallyEnds(string because)
    {
        AddBuilds();
        _host.Hub.AddBuild("APPLICATION", "cart", "2", latest: true);
        _host.Hub.AddBuild("APPLICATION", "cart", "1", active: because != "closed in the newest bundle", tags: because == "closed in the newest bundle" ? ["prune"] : []);
        switch (because)
        {
            case "inactive holder":
                _host.Hub.Server.AddBundle("old-suite", "1", ("registry.example.com/web/old", "1", [("cart", "1")]))["active"] = false;
                _host.Hub.AddBuild("CONTAINER", "registry.example.com/web/old", "1", active: false);
                _host.Hub.Server.AddBundle("old-suite", "2")["isLatest"] = true;
                break;
            case "bundle that only describes":
                _host.Hub.Server.AddBundle("old-suite", "1", (EnvironmentFile.Shop, "2.0", []), ("registry.example.com/web/old", "1", [("cart", "1")]));
                _host.Hub.Server.AddBundle("old-suite", "2")["isLatest"] = true;
                Assert.Equal(LinkCommand.Done, await LinkCommand.RunAsync(_host.CreateClient(), Test, [Shop], null, 90, false, _output, _error, Token));
                break;
            case "closed in the newest bundle":
                _host.Hub.Server.AddBundle("old-suite", "2", ("registry.example.com/web/old", "1", [("cart", "1")]))["isLatest"] = true;
                break;
            default:
                _host.Hub.AddBuild("APPLICATION", "CART", "1", latest: true);
                break;
        }

        // Also when the container that runs ends itself
        foreach (var day in new[] { 45, 86, 92 })
        {
            await PassAsync(day);

            Assert.StartsWith(because == "other case" ? "applications/cart/1  (stays)" : because == "closed in the newest bundle" ? "applications/cart/1  (inactive, retired)" : $"applications/cart/1  (over since {Day(30)})", await ShowAsync("applications/cart/1"), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TheAnswerSaysTheSameDayAsTheList()
    {
        AddBuilds();
        await RunWorkerAsync();
        Assert.Equal(LinkCommand.Done, await LinkCommand.RunAsync(_host.CreateClient(), Test, [Shop], null, 1, false, _output, _error, Token));

        // Nothing ends before it was announced for seven days
        Assert.StartsWith($"Until {Day(7)}: {Shop}", await RenewAsync(1, Test), StringComparison.Ordinal);

        Assert.Contains($"{Shop}  (until {Day(7)}, ", await ShowAsync(Test), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(2)]
    public async Task WhatWasOverBeforeAStopStaysOver(int days)
    {
        AddBuilds();
        await RunWorkerAsync();
        await LinkAsync(Test, Shop);
        await PassAsync(31);

        _host.Time.Now = _host.Time.Now.AddDays(days);
        await RunWorkerAsync();

        Assert.Contains($"{Shop}  (over since {Day(30)}, ", await ShowAsync(Test), StringComparison.Ordinal);
        Assert.Equal(LinkCommand.DoneWithProblems, await RunAsync(null, false, Test));
    }

    [Fact]
    public async Task TheLogSaysItAlsoWhenTheBuildsWereAway()
    {
        AddBuilds();
        await RunWorkerAsync();
        await LinkAsync(Test, Shop);
        await PassAsync(25);
        _host.Hub.Override = x => x.RequestUri!.AbsolutePath.EndsWith("/v1/project", StringComparison.Ordinal) ? new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError) : null;
        for (var i = 0; i < 5; i++)
        {
            _host.Time.Now = _host.Time.Now.AddDays(1);
            await Assert.ThrowsAsync<PluginFailureException>(RunWorkerAsync);
        }

        _host.Hub.Override = _ => null;
        await RunWorkerAsync();
        await RunWorkerAsync();

        Assert.Single(_host.Lines, x => x.Contains("Vardhall was stopped, or could not read the builds", StringComparison.Ordinal));
        Assert.Contains($"until {Day(35)}, ", await ShowAsync(Test), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUploadSaysTheTimeThatCounts()
    {
        using var folder = new TemporaryFolder();
        folder.Write("cart.json", """{"bomFormat":"CycloneDX","specVersion":"1.6","version":1,"metadata":{"component":{"type":"application","name":"cart","version":"5"}},"components":[{"type":"library","name":"a","version":"1","purl":"pkg:npm/a@1"}]}""");
        _host.Hub.AddBuild("APPLICATION", "cart", "5");
        await RenewAsync(90, "applications/cart/5");

        Assert.Contains($"applications/cart/5 counts by itself until {Day(90)}.", await UploadAsync(false), StringComparison.Ordinal);
        Assert.Contains("applications/cart/5 stays while it is the latest\n", await UploadAsync(true), StringComparison.Ordinal);

        async Task<string> UploadAsync(bool isLatest)
        {
            _output.GetStringBuilder().Clear();
            Assert.True(await Collector.Uploads.UploadCommand.RunAsync(_host.CreateClient(), new FileInfo(folder.GetPath("cart.json")), "cart", "5", isLatest, null, [], (_, _) => Task.CompletedTask, _output, _error, Token) == 0, _error.ToString());
            return _output.ToString();
        }
    }

    private void AddBuilds()
    {
        _host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0");
        _host.Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "9.0", latest: true);
        _host.Hub.Server.AddBundle("contoso-suite", "7.0", (EnvironmentFile.Shop, "2.0", []));
        _host.Hub.Server.AddBundle("contoso-suite", "7.1", (EnvironmentFile.Shop, "9.0", []))["isLatest"] = true;
    }

    private string Day(int days) => _start.AddDays(days).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    // The worker comes every hour, so a jump without it would be a time when Vardhall was stopped
    private async Task PassAsync(int day)
    {
        while (_host.Time.Now < _start.AddDays(day))
        {
            _host.Time.Now = _host.Time.Now.AddHours(2);
            await RunWorkerAsync();
        }
    }

    private Task RunWorkerAsync() => _host.Services.GetRequiredService<LinkWorker>().RunOnceAsync(Token);

    private async Task LinkAsync(string place, params string[] paths) =>
        Assert.True(await LinkCommand.RunAsync(_host.CreateClient(), place, paths, null, null, false, TextWriter.Null, _error, Token) != LinkCommand.Failed, _error.ToString());

    private Task<string> RenewAsync(params string[] paths) => RenewAsync(null, paths);

    private async Task<string> RenewAsync(int? days, params string[] paths)
    {
        _output.GetStringBuilder().Clear();
        Assert.True(await RunAsync(days, false, paths) == LinkCommand.Done, _error.ToString());
        return _output.ToString();
    }

    private Task<int> RunAsync(int? days, bool isDryRun, params string[] paths) => RenewCommand.RunAsync(_host.CreateClient(), new RenewRequest { Paths = paths, Days = days, IsDryRun = isDryRun }, _output, _error, Token);

    private async Task<string> ShowAsync(string path)
    {
        using var output = new StringWriter { NewLine = "\n" };
        Assert.True(await ListCommand.RunAsync(_host.CreateClient(), path, false, output, _error, Token) == ListCommand.Done, _error.ToString());
        return output.ToString();
    }
}
