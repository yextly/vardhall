using System.Text.Json.Nodes;
using Yextly.Vardhall.Collector.DependencyTrack;
using Yextly.Vardhall.Hub.FalseAlarms;
using Yextly.Vardhall.Hub.Limits;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Hub.Storage;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What the makers prove wrong, and above all what they do not.</summary>
public sealed class FalseAlarmTests : IAsyncLifetime
{
    private const string Number = "CVE-2026-1";
    private const string Ubuntu = "pkg:deb/ubuntu/quill@2.0-1ubuntu3.8?arch=amd64&distro=ubuntu-24.04";
    private const string Runtime = "pkg:nuget/runtimepack.Microsoft.NETCore.App.Runtime.linux-x64@11.0.0";

    private readonly FixesPlugin _fixes = new();
    private TestHost? _host;

    private TestHost Host => _host!;

    public async ValueTask InitializeAsync() => await _fixes.StartAsync();

    public async ValueTask DisposeAsync()
    {
        if (_host != null)
        {
            await _host.DisposeAsync();
        }

        await _fixes.DisposeAsync();
    }

    private async Task StartAsync(params string[] options) => _host = await TestHost.StartWithAsync([_fixes.Address], options);

    private JsonObject AddUbuntu(string number = Number, string purl = Ubuntu, string source = "NVD", bool isExploited = false, JsonObject? build = null)
    {
        var project = build ?? Host.Hub.AddBuild("CONTAINER", "shop", "1", tags: "env:test");
        Host.Hub.AddFinding(project, Host.Hub.AddComponent(project, "quill", "2.0-1ubuntu3.8", purl), number, source: source, isExploited: isExploited);
        return project;
    }

    private Task<Answer<FindingList>> GetListAsync(string group = "") => Host.GetAsync<FindingList>($"vulnerabilities?use=InUse{group}");

    /// <summary>A page waits only a second for the fixes. On a busy computer they can come later.</summary>
    private static async Task WaitForFixesAsync(Func<Task<Answer<IReadOnlyList<PluginStatus>>>> readPlugins)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        while ((await readPlugins()).Content.Any(x => x.Reason?.Contains("still being read", StringComparison.Ordinal) == true))
        {
            await Task.Delay(50, limit.Token);
        }
    }

    private Task WaitForFixesAsync() => WaitForFixesAsync(() => Host.GetAsync<IReadOnlyList<PluginStatus>>("plugins"));

    private static Task WaitForFixesAsync(Visitor administrator) => WaitForFixesAsync(() => administrator.GetAsync<Answer<IReadOnlyList<PluginStatus>>>("GET", "api/plugins"));

    private async Task<(int Open, int False)> CountAsync()
    {
        await WaitForFixesAsync();
        return await CountWithoutWaitingAsync();
    }

    private async Task<(int Open, int False)> CountWithoutWaitingAsync()
    {
        var list = (await GetListAsync()).Content;
        Assert.Equal(list.FalseAlarms, (await GetListAsync("&falseAlarms=true")).Content.Total);
        return (list.Total, list.FalseAlarms);
    }

    [Fact]
    public async Task WhatAttackersUsedIsNoFalseAlarmWhenTheSourceForgetsIt()
    {
        await using var host = await SignInHost.StartAsync();
        await host.RestartAsync("--plugins", $"{host.PluginAddress},{_fixes.Address}");
        var (administrator, _) = await host.SignInFirstAsync();
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        var project = host.Hub.AddBuild("CONTAINER", "shop", "1", tags: "env:test");
        var finding = host.Hub.AddFinding(project, host.Hub.AddComponent(project, "quill", "2.0-1ubuntu3.8", Ubuntu), Number);
        Assert.Equal((0, 1), await CountAsync());
        var risk = new DecisionRequest(Number, Ubuntu.Split('?')[0], DecisionKind.RiskAccepted, DecisionScope.Everywhere, null, "x", new DateOnly(2026, 1, 30));
        Assert.Equal(System.Net.HttpStatusCode.NoContent, (await administrator.SendAsync("POST", "api/decisions", risk)).Status);

        foreach (var isExploited in new[] { true, false })
        {
            finding["vulnerability"]!["isKev"] = isExploited;
            host.Time.Now += HubReader.Lifetime + TimeSpan.FromSeconds(1);
            Assert.Equal((1, 0), await CountAsync());
        }

        async Task<(int Open, int False)> CountAsync()
        {
            await WaitForFixesAsync(administrator);
            var list = (await administrator.GetAsync<Answer<FindingList>>("GET", "api/vulnerabilities")).Content;
            return (list.Total, list.FalseAlarms);
        }
    }

    [Fact]
    public async Task WhatIsAlreadyFixedLeavesTheListWithItsProof()
    {
        await StartAsync();
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        var build = AddUbuntu();
        AddUbuntu("CVE-2026-2", build: build);

        Assert.Equal((1, 1), await CountAsync());

        var overview = (await Host.GetAsync<Overview>("overview")).Content;
        Assert.Equal((1, 0, 1), (overview.FindingsInUse, overview.DecidedInUse, overview.FalseAlarmsInUse));
        var finding = (await Host.GetAsync<FindingDetail>($"vulnerability?vulnerability={Number}&component={Uri.EscapeDataString(Ubuntu.Split('?')[0])}")).Content;
        var evidence = Assert.Single(finding.Evidence);
        Assert.Equal("Canonical fixed it in version 2.0-1ubuntu3.1 of quill for Ubuntu 24.04. Installed is 2.0-1ubuntu3.8.", evidence.Text);
        Assert.Equal(("https://example.com/fix", "Invented fixes"), (evidence.Link, evidence.Plugin));
        Assert.True(Assert.Single(finding.Builds).IsFalseAlarm);
        Assert.True(finding.Summary.IsFalseAlarm);
        Assert.Equal([new(FalseAlarmCheck.UbuntuFixed, CheckMode.On, 1, 0), new(FalseAlarmCheck.DotNetPreviews, CheckMode.On, 0, 0)], (await Host.GetAsync<IReadOnlyList<FalseAlarmCheckStatus>>("false-alarm-checks")).Content);
        // The search is about what is there, whatever somebody says about it
        Assert.Equal(2, (await Host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(build)}")).Content.Components.Sum(x => x.Findings.Count + x.FalseAlarms.Count));
    }

    [Fact]
    public async Task WhatAttackersUseStaysOpenWithItsProof()
    {
        await StartAsync();
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        AddUbuntu(isExploited: true);

        Assert.Equal((1, 0), await CountAsync());
        var open = Assert.Single((await GetListAsync()).Content.Items);
        Assert.Equal((true, false), (open.IsProbablyFalse, open.IsFalseAlarm));
        Assert.Equal((0, 1), (await Host.GetAsync<IReadOnlyList<FalseAlarmCheckStatus>>("false-alarm-checks")).Content.Where(x => x.Check == FalseAlarmCheck.UbuntuFixed).Select(x => (x.Closed!.Value, x.Open!.Value)).Single());
    }

    [Theory]
    [InlineData("count", true)]
    [InlineData("off", false)]
    public async Task ACheckCanCountOnlyOrBeOff(string mode, bool isMarked)
    {
        await StartAsync($"--false-alarms:ubuntu-fixed={mode}");
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        AddUbuntu();

        Assert.Equal((1, 0), await CountAsync());
        Assert.Equal(isMarked, Assert.Single((await GetListAsync()).Content.Items).IsProbablyFalse);
    }

    [Theory]
    [InlineData("--false-alarms:ubuntu=on")]
    [InlineData("--false-alarms:ubuntu-fixed=yes")]
    [InlineData("--false-alarms:ubuntu-fixed=")]
    [InlineData("--false-alarms=off")]
    public async Task AWrongSettingStopsTheStart(string option) => await Assert.ThrowsAsync<WebHostException>(() => StartAsync(option));

    [Fact]
    public async Task AnotherSourceThatIsNotProvenWrongKeepsItOpen()
    {
        await StartAsync();
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        var alias = new JsonObject { ["cveId"] = Number, ["osvId"] = "UBUNTU-CVE-2026-1" };
        var build = Host.Hub.AddBuild("CONTAINER", "shop", "1", tags: "env:test");
        var component = Host.Hub.AddComponent(build, "quill", "2.0-1ubuntu3.8", Ubuntu);
        Host.Hub.AddFinding(build, component, Number);
        Host.Hub.AddFinding(build, component, "UBUNTU-CVE-2026-1", source: "OSV", alias: alias);

        Assert.Equal((1, 0), await CountAsync());
    }

    [Fact]
    public async Task AnotherSourceCanReportTheSourceOfThePackage()
    {
        await StartAsync();
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        var build = AddUbuntu(purl: "pkg:deb/ubuntu/libquill2@2.0-1ubuntu3.8?arch=amd64&distro=ubuntu-24.04&upstream=quill");
        var source = Host.Hub.AddComponent(build, "quill", "2.0-1ubuntu3.8", "pkg:deb/ubuntu/quill@2.0-1ubuntu3.8?arch=source&distro=ubuntu-24.04");
        Host.Hub.AddFinding(build, source, "UBUNTU-CVE-2026-1", source: "OSV", alias: new JsonObject { ["cveId"] = Number, ["osvId"] = "UBUNTU-CVE-2026-1" });

        Assert.Equal((2, 0), await CountAsync());
    }

    /// <summary>A snap can have an older one than the server.</summary>
    [Fact]
    public void AnotherVersionOfThePackageIsJudgedOnItsOwn()
    {
        Finding Create(string version) => new()
        {
            Project = Guid.Empty,
            Component = new ComponentName { Name = "quill", Version = version, Purl = $"pkg:deb/ubuntu/quill@{version}?distro=ubuntu-24.04" },
            SourcePackage = new SourcePackage("ubuntu-24.04", "quill", version),
            Vulnerability = new Vulnerability { Id = Number, Name = Number, Names = [Number], Source = "NVD", IsExploited = false },
        };
        var installed = Create("2.0-1ubuntu3.8");
        var old = Create("2.0-1ubuntu3.0");

        var set = FalseAlarmSet.Create([installed, old], FalseAlarmTests.Create(("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1")), AllOn);

        Assert.True(set.IsClosed(installed));
        Assert.False(set.IsClosed(old));
    }

    [Theory]
    [InlineData("11.0.0", false)]
    // Another version is another runtime
    [InlineData("11.0.1", true)]
    public void ARuntimeCanHaveTwoNames(string version, bool expected)
    {
        Finding Create(string name, string installed, string source, bool? hasOnlyPreviews) => new()
        {
            Project = Guid.Empty,
            Component = new ComponentName { Name = name, Version = installed, Purl = $"pkg:nuget/{name}@{installed}" },
            HasOnlyPreviews = hasOnlyPreviews,
            Vulnerability = new Vulnerability { Id = Number, Name = Number, Names = [Number], Source = source, IsExploited = false },
        };
        var finding = Create("runtimepack.Microsoft.NETCore.App.Runtime.ubuntu.26.04-x64", "11.0.0", "NVD", true);
        var other = Create("Microsoft.NETCore.App.Runtime.linux-x64", version, "GITHUB", null);

        var set = FalseAlarmSet.Create([finding, other], FalseAlarmTests.Create(("dotnet-11.0", "Microsoft.NETCore.App", Number, "11.0.0-rc.1")), AllOn);

        Assert.Equal((expected, false), (set.IsClosed(finding), set.IsClosed(other)));
    }

    [Fact]
    public async Task ANewestBuildWithTheFixDoesNotHaveItAnyMore()
    {
        await StartAsync();
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.4");
        const string Old = "pkg:deb/ubuntu/quill@2.0-1ubuntu3.1";
        AddUbuntu(purl: $"{Old}?arch=amd64&distro=ubuntu-24.04");
        AddUbuntu(build: Host.Hub.AddBuild("CONTAINER", "shop", "2", latest: true));

        await WaitForFixesAsync();
        Assert.Equal(NewestState.Free, Assert.Single((await GetListAsync()).Content.Items).Newest);
        var newest = Assert.Single((await Host.GetAsync<FindingDetail>($"vulnerability?vulnerability={Number}&component={Uri.EscapeDataString(Old)}")).Content.NewestBuilds);
        Assert.Equal((false, true), (newest.IsAffected, newest.IsFalseAlarm));
    }

    [Theory]
    [InlineData(true, NewestState.Free)]
    [InlineData(false, NewestState.Unknown)]
    public void AFalseAlarmInTheNewestBuildSaysNothingAboutASourceThatDidNotAnswer(bool isComplete, NewestState expected)
    {
        HubProject Build(string version, bool isLatest) => new() { Uuid = Guid.NewGuid(), Name = "shop", Version = version, IsContainer = true, IsLatest = isLatest, IsActive = true, Tags = [], LastImport = DateTimeOffset.UnixEpoch };
        var (old, newest) = (Build("1", false), Build("2", true));
        var open = CreateFinding(new SourcePackage("ubuntu-24.04", "quill", "2.0-1ubuntu3.1")) with { Project = old.Uuid, Component = new ComponentName { Name = "quill", Version = "2.0-1ubuntu3.1" } };
        var wrong = CreateFinding(new SourcePackage("ubuntu-24.04", "quill", "2.0-1ubuntu3.8")) with { Project = newest.Uuid };
        List<Finding> findings = [open, wrong];
        var answer = new FindingsAnswer { Findings = findings, Builds = new[] { old, newest }.ToDictionary(x => x.Uuid, _ => new BuildCheck(true, true)), Unchecked = Array.Empty<UncheckedComponent>().ToLookup(x => x.Project), Problems = [] };
        var snapshot = new Snapshot(DateTimeOffset.UnixEpoch, new InventoryAnswer([old, newest], []), [answer], isComplete, [], [], [])
            .With(FalseAlarmSet.Create(findings, Create(("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.4")), AllOn), []);

        var list = Views.FindingViews.GetList(snapshot, null, [], FindingGroup.Open, isUrgent: false, needsNewLook: false, environment: null, component: null, isByComponent: false, take: 10);

        Assert.Equal(expected, Assert.Single(list.Items).Newest);
    }

    [Fact]
    public async Task WithoutTheListOfWhatAttackersUseEverythingIsOpen()
    {
        await StartAsync();
        Host.Hub.KnowsExploited = false;
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        AddUbuntu();

        Assert.Equal((1, 0), await CountAsync());
        var list = await GetListAsync();
        Assert.True(Assert.Single(list.Content.Items).IsProbablyFalse);
        // Nothing is missing on the other pages
        Assert.Empty(list.Problems);
        Assert.Equal(new(FalseAlarmCheck.UbuntuFixed, CheckMode.On, 0, 1, 1), (await Host.GetAsync<IReadOnlyList<FalseAlarmCheckStatus>>("false-alarm-checks")).Content[0]);
    }

    [Theory]
    // Canonical has the fix as a patch of 1.24.0. The package of the maker of the software does not have it
    [InlineData("1.29.4-1~noble", "1.24.0-2ubuntu7.6", false)]
    [InlineData("1.24.0-2ubuntu7.8", "1.24.0-2ubuntu7.6", true)]
    [InlineData("1:1.24.0-2ubuntu7.8", "1:1.24.0-2ubuntu7.6", true)]
    public void APackageOfAnotherRepositoryIsNotProvenWrong(string installed, string fixedIn, bool expected) =>
        Assert.Equal(expected, FalseAlarmRules.Find(CreateFinding(new SourcePackage("ubuntu-24.04", "quill", installed)), Create(("ubuntu-24.04", "quill", Number, fixedIn))) != null);

    [Fact]
    public async Task WithoutTheDataEverythingIsOpenAndThePagesSaySo()
    {
        await StartAsync();
        var gate = new TaskCompletionSource();
        _fixes.Gate = gate.Task;
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        AddUbuntu();

        var early = await GetListAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal((1, 0), (early.Content.Total, early.Content.FalseAlarms));
        Assert.Contains("not recognized yet", Assert.Single(early.Problems), StringComparison.Ordinal);

        gate.SetResult();
        await WaitForFixesAsync();
        Assert.Contains("fixes", (await Host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content.Single(x => x.Name == "Invented fixes").Contents.Single().ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal((0, 1), await CountAsync());

        // What was fixed stays fixed, also when the plugin fails later
        _fixes.IsFailing = true;
        Host.Time.Now += TimeSpan.FromHours(1);
        Assert.Equal((0, 1), await CountAsync());
        Assert.Empty((await GetListAsync()).Problems);
    }

    [Theory]
    // The plugin does not answer, or it answers although the maker does not
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhatNobodyConfirmedForAWeekProvesNothing(bool isFailing)
    {
        await StartAsync();
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        _fixes.ConfirmedAt = Host.Time.Now;
        AddUbuntu();
        Assert.Equal((0, 1), await CountAsync());

        _fixes.IsFailing = isFailing;
        Host.Time.Now += TimeSpan.FromDays(7) - TimeSpan.FromMinutes(1);
        Assert.Equal((0, 1), await CountAsync());

        Host.Time.Now += TimeSpan.FromMinutes(10);
        Assert.Equal((1, 0), await CountAsync());
        var list = await GetListAsync();
        Assert.Contains("not recognized", Assert.Single(list.Problems), StringComparison.Ordinal);
        Assert.Contains("older than 7 days", Assert.Single(list.Details), StringComparison.Ordinal);
        var status = (await Host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content.Single(x => x.Name == "Invented fixes");
        Assert.Equal((PluginState.Failed, true, isFailing), (status.State, status.IsAnswerRefused, status.IsAnswerMissing));
        Assert.NotNull(status.AnsweredAt);

        // The next good answer counts again
        (_fixes.IsFailing, _fixes.ConfirmedAt) = (false, null);
        Host.Time.Now += TimeSpan.FromMinutes(10);
        Assert.Equal((0, 1), await CountAsync());
    }

    /// <summary>The plugin does not know the age in the question, as an older one, and gives all it has.</summary>
    [Theory]
    [InlineData(3, 2, true)]
    [InlineData(3, 4, false)]
    [InlineData(14, 13, true)]
    [InlineData(14, 15, false)]
    public async Task FixesCountForTheChosenDays(int limit, int days, bool isUsed)
    {
        await using var host = await SignInHost.StartAsync();
        await host.RestartAsync("--plugins", $"{host.PluginAddress},{_fixes.Address}");
        var (administrator, _) = await host.SignInFirstAsync();
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        _fixes.ConfirmedAt = host.Time.Now.AddDays(-days);
        var project = host.Hub.AddBuild("CONTAINER", "shop", "1", tags: "env:test");
        host.Hub.AddFinding(project, host.Hub.AddComponent(project, "quill", "2.0-1ubuntu3.8", Ubuntu), Number);
        Assert.Equal(days < 7 ? 1 : 0, (await GetAsync()).Content.FalseAlarms);

        // The clock stands still, so the change counts at once
        await SignInHost.SetLimitsAsync(administrator, (LimitNames.FixesAge, limit));

        var answer = await GetAsync();
        Assert.Equal(isUsed ? (0, 1) : (1, 0), (answer.Content.Total, answer.Content.FalseAlarms));
        Assert.Equal(!isUsed, answer.Details.Any(x => x.Contains($"older than {limit} days", StringComparison.Ordinal)));
        Assert.Equal([TimeSpan.FromDays(7), TimeSpan.FromDays(limit)], _fixes.Ages.Distinct());

        async Task<Answer<FindingList>> GetAsync()
        {
            await WaitForFixesAsync(administrator);
            return await administrator.GetAsync<Answer<FindingList>>("GET", "api/vulnerabilities");
        }
    }

    [Fact]
    public async Task TheLastFixesCountForTheNewLimitWhenTheirSourceIsSilent()
    {
        await using var host = await SignInHost.StartAsync();
        await host.RestartAsync("--plugins", $"{host.PluginAddress},{_fixes.Address}");
        var (administrator, _) = await host.SignInFirstAsync();
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        _fixes.ConfirmedAt = host.Time.Now.AddDays(-2);
        var project = host.Hub.AddBuild("CONTAINER", "shop", "1", tags: "env:test");
        host.Hub.AddFinding(project, host.Hub.AddComponent(project, "quill", "2.0-1ubuntu3.8", Ubuntu), Number);
        await WaitForFixesAsync(administrator);
        Assert.Equal(1, await CountAsync());

        // Nobody knows yet what the plugin says to the new question, so what it said before does not count
        var gate = new TaskCompletionSource();
        _fixes.Gate = gate.Task;
        await SignInHost.SetLimitsAsync(administrator, (LimitNames.FixesAge, 14));
        Assert.Equal(0, await CountAsync());
        _fixes.IsFailing = true;
        gate.SetResult();
        await WaitForFixesAsync(administrator);
        Assert.Equal(1, await CountAsync());

        await SignInHost.SetLimitsAsync(administrator, (LimitNames.FixesAge, 3));
        await WaitForFixesAsync(administrator);
        Assert.Equal(1, await CountAsync());

        await SignInHost.SetLimitsAsync(administrator, (LimitNames.FixesAge, 1));
        await WaitForFixesAsync(administrator);
        Assert.Equal(0, await CountAsync());

        async Task<int> CountAsync() => (await administrator.GetAsync<Answer<FindingList>>("GET", "api/vulnerabilities")).Content.FalseAlarms;
    }

    /// <summary>A higher limit brings back a release that nobody confirmed for longer, so the time of the whole answer goes back.</summary>
    [Fact]
    public async Task OlderFixesOfAHigherLimitAreKept()
    {
        await using var host = await SignInHost.StartAsync();
        await host.RestartAsync("--plugins", $"{host.PluginAddress},{_fixes.Address}");
        var (administrator, _) = await host.SignInFirstAsync();
        var project = host.Hub.AddBuild("CONTAINER", "shop", "1", tags: "env:test");
        host.Hub.AddFinding(project, host.Hub.AddComponent(project, "quill", "2.0-1ubuntu3.8", Ubuntu), Number);
        Assert.Equal(0, await CountAsync());

        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        _fixes.ConfirmedAt = host.Time.Now.AddDays(-10);
        await SignInHost.SetLimitsAsync(administrator, (LimitNames.FixesAge, 14));
        Assert.Equal(1, await CountAsync());

        _fixes.IsFailing = true;
        host.Time.Now += HubReader.Lifetime + TimeSpan.FromSeconds(1);
        Assert.Equal(1, await CountAsync());

        async Task<int> CountAsync()
        {
            await WaitForFixesAsync(administrator);
            return (await administrator.GetAsync<Answer<FindingList>>("GET", "api/vulnerabilities")).Content.FalseAlarms;
        }
    }

    [Theory]
    [InlineData(3, 2, 1)]
    [InlineData(3, 4, 0)]
    [InlineData(14, 13, 1)]
    [InlineData(14, 15, 0)]
    public async Task ASilentSourceOfVulnerabilitiesCountsForTheChosenDays(int limit, int days, int expected)
    {
        await using var host = await SignInHost.StartAsync();
        await using var scanner = new InventedPlugin();
        await scanner.StartAsync();
        await host.RestartAsync("--plugins", $"{host.PluginAddress},{_fixes.Address},{scanner.Address}");
        var (administrator, app) = await host.SignInFirstAsync();
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        var project = host.Hub.AddBuild("CONTAINER", "shop", "1", tags: "env:test");
        host.Hub.AddFinding(project, host.Hub.AddComponent(project, "quill", "2.0-1ubuntu3.8", Ubuntu), Number);
        scanner.AddBuild(FakeHub.GetId(project));
        await SignInHost.SetLimitsAsync(administrator, (LimitNames.RuleSourceAge, limit));
        Assert.Equal(1, await CountAsync());

        await scanner.DisposeAsync();
        host.Time.Now += TimeSpan.FromDays(days);
        administrator = host.CreateVisitor();
        await administrator.SignInAsync("admin", SignInHost.Password, app.GetCode());

        Assert.Equal(expected, await CountAsync());

        async Task<int> CountAsync()
        {
            await WaitForFixesAsync(administrator);
            return (await administrator.GetAsync<Answer<FindingList>>("GET", "api/vulnerabilities")).Content.FalseAlarms;
        }
    }

    /// <summary>The fixes are new, but nobody knows whether attackers use it since the last answer about vulnerabilities.</summary>
    [Fact]
    public async Task ASourceThatIsSilentForTooLongOpensThemAgain()
    {
        await StartAsync();
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        AddUbuntu();
        Assert.Equal((0, 1), await CountAsync());

        await Host.Plugin.StopAsync();
        Host.Time.Now += TimeSpan.FromDays(7) - TimeSpan.FromMinutes(1);
        Assert.Equal((0, 1), await CountAsync());

        Host.Time.Now += TimeSpan.FromMinutes(10);
        Assert.Equal((1, 0), await CountAsync());
        var list = await GetListAsync();
        Assert.Contains(list.Problems, x => x.StartsWith("The false alarms are in the lists", StringComparison.Ordinal));
        // It is still said that it probably is one
        Assert.True(Assert.Single(list.Content.Items).IsProbablyFalse);
        Assert.Equal(1, (await Host.GetAsync<IReadOnlyList<FalseAlarmCheckStatus>>("false-alarm-checks")).Content.Sum(x => x.HeldBack));
    }

    /// <summary>Nobody knows what is in a container that never answered. It could say that attackers use it.</summary>
    [Fact]
    public async Task ASourceThatNeverAnsweredKeepsThemOpen()
    {
        _host = await TestHost.StartWithAsync([_fixes.Address, "http://127.0.0.1:1"]);
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        AddUbuntu();

        Assert.Equal((1, 0), await CountAsync());
        var list = await GetListAsync();
        Assert.Contains(list.Problems, x => x.StartsWith("The false alarms are in the lists", StringComparison.Ordinal));
        Assert.True(Assert.Single(list.Content.Items).IsProbablyFalse);
        Assert.Equal(1, (await Host.GetAsync<IReadOnlyList<FalseAlarmCheckStatus>>("false-alarm-checks")).Content.Sum(x => x.HeldBack));
    }

    /// <summary>It answers, and Vardhall does not use it. So nobody knows here what it would say.</summary>
    [Fact]
    public async Task ASourceThatIsNotUsedKeepsThemOpenToo()
    {
        await using var second = new InventedPlugin();
        second.Description.Id = "dependency-track";
        await second.StartAsync();
        _host = await TestHost.StartWithAsync([_fixes.Address, second.Address]);
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        AddUbuntu();

        Assert.Equal((1, 0), await CountAsync());
        Assert.Contains((await GetListAsync()).Problems, x => x.Contains("is missing or older than 7 days", StringComparison.Ordinal));
    }

    /// <summary>A notice about false alarms in the lists would be wrong when none is there because of it.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task ASourceThatIsSilentForTooLongIsOnlyNamedWhenItOpensSomething(bool isDecided, bool isNamed)
    {
        await using var host = await SignInHost.StartAsync();
        await host.RestartAsync("--plugins", $"{host.PluginAddress},{_fixes.Address}");
        var (administrator, app) = await host.SignInFirstAsync();
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        var project = host.Hub.AddBuild("CONTAINER", "shop", "1", tags: "env:test");
        host.Hub.AddFinding(project, host.Hub.AddComponent(project, "quill", "2.0-1ubuntu3.8", Ubuntu), Number);
        await WaitForFixesAsync(administrator);
        Assert.Equal(1, (await GetListAsync()).Content.FalseAlarms);
        if (isDecided)
        {
            var decision = new DecisionRequest(Number, Ubuntu.Split('?')[0], DecisionKind.NotAffected, DecisionScope.Everywhere, null, "x", new DateOnly(2026, 1, 30));
            Assert.Equal(System.Net.HttpStatusCode.NoContent, (await administrator.SendAsync("POST", "api/decisions", decision)).Status);
        }

        await host.StopPluginAsync();
        host.Time.Now += TimeSpan.FromDays(8);
        // Nobody stays signed in for so long
        administrator = host.CreateVisitor();
        await administrator.SignInAsync("admin", SignInHost.Password, app.GetCode());
        await WaitForFixesAsync(administrator);

        var list = await GetListAsync();
        Assert.Equal((isDecided ? 0 : 1, 0), (list.Content.Total, list.Content.FalseAlarms));
        Assert.Equal(isNamed, list.Problems.Any(x => x.StartsWith("The false alarms are in the lists", StringComparison.Ordinal)));

        Task<Answer<FindingList>> GetListAsync() => administrator.GetAsync<Answer<FindingList>>("GET", "api/vulnerabilities");
    }

    [Fact]
    public async Task AWeekWithoutAnyPageEndsTheLastAnswerToo()
    {
        await StartAsync();
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        AddUbuntu();
        Assert.Equal((0, 1), await CountAsync());

        // The next answer is not there yet
        var gate = new TaskCompletionSource();
        _fixes.Gate = gate.Task;
        Host.Time.Now += TimeSpan.FromHours(1);
        Assert.Equal((0, 1), await CountWithoutWaitingAsync());

        Host.Time.Now += TimeSpan.FromDays(8);
        Assert.Equal((1, 0), await CountWithoutWaitingAsync());
        Assert.Contains("not recognized yet", Assert.Single((await GetListAsync()).Problems), StringComparison.Ordinal);

        // This answer is as old as its question, so only the next one counts
        gate.SetResult();
        Assert.Equal((1, 0), await CountAsync());
        Host.Time.Now += TimeSpan.FromMinutes(10);
        await GetListAsync();
        Assert.Equal((0, 1), await CountAsync());
    }

    [Fact]
    public async Task APluginThatNeverAnsweredHidesNothing()
    {
        await StartAsync();
        _fixes.IsFailing = true;
        AddUbuntu();
        await WaitForFixesAsync();

        var list = await GetListAsync();

        Assert.Equal((1, 0), (list.Content.Total, list.Content.FalseAlarms));
        Assert.Contains("A part of the false alarms is not recognized", Assert.Single(list.Problems), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("preview7", "11.0.0-rc.1.26425.128", 1)]
    [InlineData("rc1", "11.0.0", 1)]
    // Fixed only later
    [InlineData("rc1", "11.0.1", 0)]
    // NVD names the final version
    [InlineData("*", "11.0.0-rc.1.26425.128", 0)]
    [InlineData("-", "11.0.0-rc.1.26425.128", 0)]
    public async Task APreviewIsNotTheFinalVersion(string update, string fixedIn, int expected)
    {
        await StartAsync();
        _fixes.Add("dotnet-11.0", "Microsoft.NETCore.App", Number, fixedIn);
        var build = Host.Hub.AddBuild("CONTAINER", "shop", "1", tags: "env:test");
        var component = Host.Hub.AddComponent(build, "runtimepack.Microsoft.NETCore.App.Runtime.linux-x64", "11.0.0", Runtime);
        component["cpe"] = "cpe:2.3:a:microsoft:.net:11.0.0:*:*:*:*:*:*:*";
        Host.Hub.AddFinding(build, component, Number);
        Host.Hub.Affected[Number] = [new JsonObject { ["identityType"] = "CPE", ["identity"] = $"cpe:2.3:a:microsoft:.net:11.0.0:{update}:*:*:*:*:*:*", ["versionType"] = "EXACT", ["version"] = "11.0.0" }];

        Assert.Equal((1 - expected, expected), await CountAsync());
    }

    [Theory]
    // The installed version is older, or exactly the fixed one
    [InlineData("ubuntu-24.04", "quill", "2.0-1ubuntu3.10", "NVD", Number, false)]
    [InlineData("ubuntu-24.04", "quill", "2.0-1ubuntu3.8", "NVD", Number, true)]
    // Another release, package, source or number
    [InlineData("ubuntu-22.04", "quill", "2.0-1ubuntu3.1", "NVD", Number, false)]
    [InlineData("ubuntu-24.04", "inkpot", "2.0-1ubuntu3.1", "NVD", Number, false)]
    [InlineData("ubuntu-24.04", "quill", "2.0-1ubuntu3.1", "OSV", Number, false)]
    [InlineData("ubuntu-24.04", "quill", "2.0-1ubuntu3.1", "NVD", "CVE-2026-2", false)]
    // The version of the binary package can have another epoch than the one of its source
    [InlineData("ubuntu-24.04", "quill", "1:1.0-1", "NVD", Number, false)]
    [InlineData("ubuntu-24.04", "quill", "unknown", "NVD", Number, false)]
    public void OnlyACompleteProofCounts(string release, string package, string version, string source, string number, bool expected)
    {
        var finding = CreateFinding(new SourcePackage("ubuntu-24.04", "quill", "2.0-1ubuntu3.8"), source);

        Assert.Equal(expected, FalseAlarmRules.Find(finding, Create((release, package, number, version))) != null);
    }

    [Fact]
    public void EveryFixIsNeeded()
    {
        var finding = CreateFinding(new SourcePackage("ubuntu-24.04", "quill", "2.0-1ubuntu3.8"));

        Assert.Null(FalseAlarmRules.Find(finding, Create(("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1"), ("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.9"))));
        Assert.Contains("ubuntu3.4", FalseAlarmRules.Find(finding, Create(("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.4"), ("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1")))!.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void NobodySaidWhetherAttackersUseIt(bool? isExploited)
    {
        var finding = CreateFinding(new SourcePackage("ubuntu-24.04", "quill", "2.0-1ubuntu3.8"));
        finding = finding with { Vulnerability = finding.Vulnerability with { IsExploited = isExploited } };

        var set = FalseAlarmSet.Create([finding], Create(("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1")), AllOn);

        Assert.NotNull(set.Find(finding));
        Assert.Equal(isExploited == false, set.IsClosed(finding));
    }

    [Theory]
    [InlineData("GHSA-a", true, false)]
    // Only a third source links the two, in another build
    [InlineData("GHSA-b", true, false)]
    [InlineData("GHSA-c", true, true)]
    [InlineData("GHSA-a", null, true)]
    public void WhatAttackersUseUnderALinkedNumberStaysOpen(string number, bool? isExploited, bool isClosed)
    {
        Finding Other(string id, string[] names, bool? used) =>
            CreateFinding(new SourcePackage("ubuntu-24.04", "inkpot", "1.0")) with { Vulnerability = new Vulnerability { Id = id, Name = id, Names = names, Source = "GITHUB", IsExploited = used } };
        var finding = CreateFinding(new SourcePackage("ubuntu-24.04", "quill", "2.0-1ubuntu3.8"));
        finding = finding with { Vulnerability = finding.Vulnerability with { Names = [Number, "GHSA-a"] } };

        var set = FalseAlarmSet.Create([finding, Other(number, [number], isExploited), Other("OSV-1", ["OSV-1", "ghsa-a", "GHSA-b"], false)], Create(("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1")), AllOn);

        Assert.NotNull(set.Find(finding));
        Assert.Equal(isClosed, set.IsClosed(finding));
    }

    [Fact]
    public async Task WhatAttackersUseUnderALinkedNumberIsUrgent()
    {
        await StartAsync();
        _fixes.Add("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1");
        var build = AddUbuntu();
        Assert.Equal((0, 1), await CountAsync());

        var alias = new JsonObject { ["cveId"] = Number, ["ghsaId"] = "GHSA-aaaa-bbbb-cccc" };
        Host.Hub.AddFinding(build, Host.Hub.AddComponent(build, "ink", "1.0", "pkg:npm/ink@1.0"), "GHSA-aaaa-bbbb-cccc", source: "GITHUB", alias: alias, isExploited: true);
        Host.Time.Now += HubReader.Lifetime;

        Assert.Equal((2, 0), await CountAsync());
        var finding = (await Host.GetAsync<FindingDetail>($"vulnerability?vulnerability={Number}&component={Uri.EscapeDataString(Ubuntu.Split('?')[0])}")).Content;
        Assert.Equal((true, true, 1), (finding.Summary.IsExploited, finding.Summary.IsUrgent, finding.Evidence.Count));
        Assert.Equal(2, (await Host.GetAsync<FindingList>("vulnerabilities?use=InUse&urgent=true")).Content.Total);
    }

    [Fact]
    public void ADecisionOfAPersonComesFirst()
    {
        var decided = CreateFinding(new SourcePackage("ubuntu-24.04", "quill", "2.0-1ubuntu3.8"));
        var other = CreateFinding(new SourcePackage("ubuntu-24.04", "quill", "2.0-1ubuntu3.8")) with { Component = new ComponentName { Name = "inkpot", Version = "1" } };
        var project = new HubProject { Uuid = decided.Project, Name = "shop", Version = "1", IsContainer = true, IsLatest = false, IsActive = true, Tags = [], LastImport = DateTimeOffset.UnixEpoch };
        List<Finding> findings = [decided, other with { Project = project.Uuid }];
        var answer = new FindingsAnswer { Findings = findings, Builds = new Dictionary<Guid, BuildCheck> { [project.Uuid] = new(true, true) }, Unchecked = Array.Empty<UncheckedComponent>().ToLookup(x => x.Project), Problems = [] };
        var reading = new Snapshot(DateTimeOffset.UnixEpoch, new InventoryAnswer([project], []), [answer], isComplete: true, [], [], []);
        var decision = new Decision { Id = Guid.NewGuid(), Vulnerability = Number, Component = decided.Component.Key, Kind = DecisionKind.NotAffected, Scope = DecisionScope.Everywhere, Reason = "x", MadeBy = "x", MadeAt = default };
        var set = FalseAlarmSet.Create(findings, Create(("ubuntu-24.04", "quill", Number, "2.0-1ubuntu3.1")), AllOn);

        // In both orders, because neither may undo the other
        foreach (var snapshot in new[] { reading.With(set, []).With(new Decisions.DecisionSet([decision], default)), reading.With(new Decisions.DecisionSet([decision], default)).With(set, []) })
        {
            Assert.Equal((0, "quill", "inkpot"), (snapshot.Findings!.Count, Assert.Single(snapshot.Decided).Component.Name, Assert.Single(snapshot.FalseAlarms).Component.Name));
            Assert.Same(reading, snapshot.WithoutDecisions);
        }
    }

    [Theory]
    [InlineData("1.0", "1.0", 0)]
    [InlineData("1.0~rc1-1", "1.0-1", -1)]
    [InlineData("1.0-1ubuntu3.10", "1.0-1ubuntu3.8", 1)]
    [InlineData("1:0.9", "2.0", 1)]
    [InlineData("1.0", "1.0-0", 0)]
    [InlineData("1.0a", "1.0+", -1)]
    [InlineData("1.0", "1.0a", -1)]
    [InlineData("1.007", "1.7", 0)]
    [InlineData("1.0-1~", "1.0-1", -1)]
    [InlineData("99999999999999999999999.1", "99999999999999999999998.2", 1)]
    [InlineData("3.5.5-1ubuntu3.7", "3.5.5-1ubuntu3", 1)]
    [InlineData("1.0+dfsg-2build1", "1.0+dfsg-2", 1)]
    [InlineData("", "1.0", null)]
    [InlineData("1.0", "latest", null)]
    [InlineData("a:1.0", "1.0", null)]
    [InlineData("1.0 beta", "1.0", null)]
    public void VersionsAreComparedAsDpkgDoes(string first, string second, int? expected)
    {
        Assert.Equal(expected, DebianVersion.Compare(first, second) is { } order ? Math.Sign(order) : null);
        Assert.Equal(-expected, DebianVersion.Compare(second, first) is { } other ? Math.Sign(other) : null);
    }

    private static Finding CreateFinding(SourcePackage package, string source = "NVD") => new()
    {
        Project = Guid.NewGuid(),
        Component = new ComponentName { Name = "quill", Version = "2.0-1ubuntu3.8", Purl = Ubuntu.Split('?')[0] },
        SourcePackage = package,
        Vulnerability = new Vulnerability { Id = Number, Name = Number, Names = [Number], Source = source, IsExploited = false },
    };

    private static FalseAlarmSettings AllOn => new(Enum.GetValues<FalseAlarmCheck>().ToDictionary(x => x, _ => CheckMode.On));

    private static FixCatalog Create(params (string Release, string Package, string Number, string Version)[] fixes) =>
        new(fixes.Select(x => (x.Release, x.Package, x.Number, new KnownFix(x.Version, null, "Invented fixes"))));
}
