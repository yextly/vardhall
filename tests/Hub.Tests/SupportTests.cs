using System.Net;
using System.Text.Json.Nodes;
using Google.Protobuf.WellKnownTypes;
using Microsoft.Extensions.DependencyInjection;
using Yextly.Vardhall.Collector.Tests;
using Yextly.Vardhall.Hub.Reading;
using Yextly.Vardhall.Plugins;
using Yextly.Vardhall.Plugins.V1;
using Yextly.Vardhall.Web.Client.Contracts;

namespace Yextly.Vardhall.Hub.Tests;

/// <summary>What the host concludes from support dates. Today is 2026-01-01.</summary>
public sealed class SupportTests : IAsyncLifetime
{
    private readonly SupportPlugin _dates = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("vardhall-").FullName;
    private TestHost? _host;

    private TestHost Host => _host!;

    private FakeHub Hub => Host.Hub;

    public async ValueTask InitializeAsync()
    {
        await _dates.StartAsync();
        _host = await TestHost.StartWithAsync([_dates.Address]);
    }

    public async ValueTask DisposeAsync()
    {
        await _host!.DisposeAsync();
        await _dates.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData("1.0", SupportState.Ended)]
    [InlineData("2.0", SupportState.EndsSoon)]
    [InlineData("3.0", SupportState.EndsSoon)]
    [InlineData("4.0", SupportState.Supported)]
    [InlineData("5.0", SupportState.Supported)]
    [InlineData("6.0", SupportState.Ended)]
    [InlineData("7.0", SupportState.NotKnown)]
    [InlineData("", SupportState.NotKnown)]
    public async Task TheStateFollowsFromTheLastDay(string version, SupportState state)
    {
        // The last day itself is still one with support, and 90 days are soon
        _dates.Add("Quill", "pkg:nuget/Quill", ("1", "2025-12-31"), ("2", "2026-01-01"), ("3", "2026-04-01"), ("4", "2026-04-02"), ("5", ""), ("6", "ended"));
        AddShop("Quill", version, version.Length == 0 ? "pkg:nuget/Quill" : $"pkg:nuget/Quill@{version}");

        var item = Assert.Single(await GetItemsAsync());

        Assert.Equal(state, item.State);
        Assert.Equal([version], item.Versions);
        Assert.Equal(1, item.Environments);
    }

    [Theory]
    [InlineData("4.8.1", "4.8.1")]
    [InlineData("4.8.1.5", "4.8.1")]
    [InlineData("4.8.2", "4.8")]
    [InlineData("v4.8-beta", "4.8")]
    [InlineData("4.80", null)]
    [InlineData("4.8.1k", "4.8.1")]
    [InlineData("4.8.1k-fips", "4.8.1")]
    [InlineData("10.0.20348.2700", "2022")]
    [InlineData("10.0.20349", null)]
    public async Task TheLongestLineWins(string version, string? line)
    {
        var product = _dates.Add("Quill", "pkg:generic/quill", ("4.8", "2027-01-01"), ("4.8.1", "2028-01-01"), ("2022", "2029-01-01"));
        product.Releases[2].LatestVersion = "10.0.20348";
        AddShop("quill", version, $"pkg:generic/quill@{version}");

        Assert.Equal(line, Assert.Single(await GetItemsAsync()).Line);
    }

    /// <summary>As "vardhall collect" writes it: without a package URL, and with its lowest version.</summary>
    [Theory]
    [InlineData("Microsoft.NETCore.App", null)]
    [InlineData("Microsoft.AspNetCore.App", null)]
    [InlineData("Microsoft.NETCore.App.Runtime.linux-x64", "pkg:nuget/Microsoft.NETCore.App.Runtime.linux-x64@8.0.0")]
    public async Task ASharedRuntimeIsDotNet(string name, string? purl)
    {
        _dates.Add("Microsoft .NET", "pkg:nuget/Microsoft.NETCore.App", ("8", "2025-11-10"));
        AddShop(name, "8.0.0", purl);

        var item = Assert.Single(await GetItemsAsync());

        Assert.Equal(("Microsoft .NET 8", SupportState.Ended), (item.Name, item.State));
    }

    [Fact]
    public async Task APackageOfADistributionFollowsTheDistribution()
    {
        var os = _dates.Add("ubuntu-linux", null, ("24.04", "2029-05-31"));
        os.Aliases.Add("Ubuntu");
        os.Releases[0].ExtendedSupport = new Plugins.V1.SupportEnd { LastDay = "2034-04-25" };
        _dates.Add("Python", "pkg:deb/ubuntu/python3", ("3", "2020-01-01"));
        var shop = AddShop("python3", "3.12", "pkg:deb/ubuntu/python3@3.12");
        Hub.AddComponent(shop, "ubuntu", "24.04", null)["classifier"] = "OPERATING_SYSTEM";
        // Only a library with this name
        Hub.AddComponent(shop, "Ubuntu", "1.0", "pkg:npm/ubuntu@1.0");

        var list = (await Host.GetAsync<SupportList>("support")).Content;

        var item = Assert.Single(list.Items);
        Assert.Equal((SupportState.Supported, new DateOnly(2029, 5, 31), new DateOnly(2034, 4, 25)), (item.State, item.LastDay, item.ExtendedLastDay));
        Assert.Equal((1, 1), (list.FromDistribution, list.NotCovered));
    }

    [Fact]
    public async Task ACpeNameCountsOnlyWhereItIsNoGuess()
    {
        var product = _dates.Add("Quill server", "pkg:docker/library/quill", ("1", "2025-01-01"));
        product.Cpes.Add("cpe:/a:contoso:quill");
        var shop = AddShop("quill", "1.2", "pkg:npm/quill@1.2");
        Hub.Server.Components[FakeHub.GetId(shop)][0]["cpe"] = "cpe:2.3:a:contoso:quill:1.2:*:*:*:*:*:*:*";
        Assert.Empty(await GetItemsAsync());

        Hub.AddComponent(shop, "quill-server", "1.3", null)["cpe"] = "cpe:2.3:a:Contoso:Quill:1.3:*:*:*:*:*:*:*";
        shop["lastBomImport"] = shop["lastBomImport"]!.GetValue<long>() + 1000;
        Host.Time.Now += HubReader.Lifetime;

        Assert.Equal(["1.3"], Assert.Single(await GetItemsAsync()).Versions);
    }

    [Fact]
    public async Task AnIdentifierOfTwoProductsIsTheOneWithTheVersion()
    {
        _dates.Add("Quill", "pkg:pypi/quill", ("9", "2025-01-01"));
        _dates.Add("Quill core", "pkg:pypi/quill", ("2.16", "2027-01-01"));
        AddShop("quill", "2.16.1", "pkg:pypi/quill@2.16.1");

        Assert.Equal("Quill core 2.16", Assert.Single(await GetItemsAsync()).Name);
    }

    [Fact]
    public async Task WhatNobodyPublishesIsCountedAndNeverCalledSupported()
    {
        _dates.Add("Quill", "pkg:nuget/Quill", ("1", ""));
        AddShop("Ink", "1.0", "pkg:nuget/Ink@1.0");
        AddShop("Ink", "1.0", "pkg:nuget/Ink@1.0", "other");

        var list = (await Host.GetAsync<SupportList>("support?use=InUse")).Content;

        Assert.Empty(list.Items);
        Assert.Equal(1, list.NotCovered);
        Assert.All(list.Counts!.Values, x => Assert.Equal(0, x));
    }

    [Fact]
    public async Task ToFixIsWhatHasEndedOrEndsSoon()
    {
        _dates.Add("Quill", "pkg:nuget/Quill", ("1", "2025-12-31"), ("2", "2026-01-01"), ("3", "2030-01-01"), ("4", "ended"));
        var shop = AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0");
        foreach (var version in new[] { "2.0", "3.0", "4.0", "5.0" })
        {
            Hub.AddComponent(shop, "Quill", version, $"pkg:nuget/Quill@{version}");
        }

        var list = (await Host.GetAsync<SupportList>("support?toFix=true")).Content;

        Assert.Equal(["1", "4", "2"], list.Items.Select(x => x.Line));
        // What is not shown is still counted
        Assert.Equal((3, 1, 1), (list.Total, list.Counts![SupportState.NotKnown], list.Counts[SupportState.Supported]));
        Assert.All(list.Items, x => Assert.Equal("Invented dates", x.Source));
    }

    [Fact]
    public async Task ALineNamesTheFilesThatContainIt()
    {
        _dates.Add("Quill", "pkg:golang/quill", ("1", "ended"));
        var shop = AddShop("quill", "v1.5", "pkg:golang/quill@v1.5");
        // The search of the hub finds longer versions too
        var other = Hub.AddComponent(shop, "quill", "v1.50", "pkg:golang/quill@v1.50");
        Hub.Files[Hub.Server.Components[FakeHub.GetId(shop)][0]["uuid"]!.GetValue<string>()] = ["/usr/bin/scribe"];
        Hub.Files[other["uuid"]!.GetValue<string>()] = ["/usr/bin/other"];

        var files = (await Host.GetAsync<SupportDetail>("support-line?product=Quill&line=1")).Content.Files!;

        Assert.Equal(["/usr/bin/other", "/usr/bin/scribe"], files.Select(x => x.Path));
        Assert.All(files, x => Assert.Single(x.Builds));
        Assert.Equal(2, CountFileReads());

        await Host.GetAsync<SupportDetail>("support-line?product=Quill&line=1");
        Assert.Equal(2, CountFileReads());
    }

    [Theory]
    [InlineData(100, 1, true)]
    [InlineData(101, 1, false)]
    [InlineData(60, 2, true)]
    public async Task TheFilesAreLookedUpInUpTo100Builds(int builds, int timesInEach, bool isKnown)
    {
        _dates.Add("Quill", "pkg:golang/quill", ("1", "ended"));
        for (var i = 0; i < builds; i++)
        {
            var build = AddShop("quill", "v1.5", "pkg:golang/quill@v1.5", $"shop-{i}");
            for (var again = 1; again < timesInEach; again++)
            {
                Hub.AddComponent(build, "quill", "v1.5", "pkg:golang/quill@v1.5");
            }
        }

        Assert.Equal(isKnown, (await Host.GetAsync<SupportDetail>("support-line?product=Quill&line=1")).Content.Files != null);
        Assert.Equal(isKnown ? builds * timesInEach : 0, CountFileReads());
    }

    [Fact]
    public async Task TheFilesOfManyVersionsAreNotLookedUp()
    {
        _dates.Add("Quill", "pkg:golang/quill", ("1", "ended"));
        for (var i = 0; i < 6; i++)
        {
            AddShop("quill", $"v1.{i}", $"pkg:golang/quill@v1.{i}", $"shop-{i}");
        }

        Assert.Null((await Host.GetAsync<SupportDetail>("support-line?product=Quill&line=1")).Content.Files);
        Assert.Equal(0, CountFileReads());
    }

    [Fact]
    public async Task ASlowLookupDoesNotHoldThePageAndIsThereLater()
    {
        _dates.Add("Quill", "pkg:golang/quill", ("1", "ended"));
        var shop = AddShop("quill", "v1.5", "pkg:golang/quill@v1.5");
        Hub.Files[Hub.Server.Components[FakeHub.GetId(shop)][0]["uuid"]!.GetValue<string>()] = ["/usr/bin/scribe"];
        using var gate = new ManualResetEventSlim();
        Hub.Override = x =>
        {
            if (x.RequestUri!.AbsolutePath.EndsWith("/property", StringComparison.Ordinal))
            {
                gate.Wait(TimeSpan.FromSeconds(30));
            }

            return null;
        };

        try
        {
            Assert.Null((await Host.GetAsync<SupportDetail>("support-line?product=Quill&line=1")).Content.Files);
        }
        finally
        {
            gate.Set();
        }

        var files = (await Host.GetAsync<SupportDetail>("support-line?product=Quill&line=1")).Content.Files!;
        Assert.Equal("/usr/bin/scribe", Assert.Single(files).Path);
        Assert.Equal(1, CountFileReads());
    }

    [Fact]
    public async Task ALineIsShownAlsoWhenItsFilesCannotBeRead()
    {
        _dates.Add("Quill", "pkg:golang/quill", ("1", "ended"));
        AddShop("quill", "v1.5", "pkg:golang/quill@v1.5");
        Hub.Override = x => x.RequestUri!.AbsolutePath.EndsWith("/property", StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.InternalServerError) : null;

        Assert.Null((await Host.GetAsync<SupportDetail>("support-line?product=Quill&line=1")).Content.Files);
    }

    [Fact]
    public async Task ALineNamesWhereItRunsAndWhetherTheNewestBuildHasIt()
    {
        _dates.Add("Quill", "pkg:nuget/Quill", ("1", "2025-01-01"), ("2", ""));
        const string Image = "registry.example.com/shop";
        Hub.AddBuild("CONTAINER", Image, "1.0", tags: ["env:cluster-1/customer-a", "env:cluster-1"]);
        var old = Hub.AddBuild("APPLICATION", "Shop", "1.0");
        Hub.AddComponent(old, "Quill", "1.0", "pkg:nuget/Quill@1.0");
        Hub.AddComponent(old, "Quill", "1.5", "pkg:nuget/Quill@1.5");
        Hub.AddComponent(Hub.AddBuild("APPLICATION", "Shop", "2.0", latest: true), "Quill", "2.0", "pkg:nuget/Quill@2.0");
        Hub.Server.AddBundle("Suite", "2026.1", (Image, "1.0", [("Shop", "1.0")]));

        var item = Assert.Single(await GetItemsAsync("?use=InUse&state=Ended"));
        Assert.Equal((2, NewestState.Free, FindingUse.InUse), (item.Environments, item.Newest, item.Use));
        Assert.Equal(["1.0", "1.5"], item.Versions);

        var detail = (await Host.GetAsync<SupportDetail>("support-line?product=Quill&line=1")).Content;
        Assert.Equal(["cluster-1", "cluster-1/customer-a"], detail.Usage.Select(x => x.Environment));
        Assert.Equal("Suite", Assert.Single(detail.Bundles).Name);
        Assert.Equal(2, detail.Components.Count);
        Assert.False(Assert.Single(detail.NewestBuilds).IsAffected);

        Assert.Equal("2", Assert.Single(await GetItemsAsync("?use=Newest")).Line);
        Assert.Equal(HttpStatusCode.NotFound, (await Host.SendAsync("api/support-line?product=Quill&line=3")).Status);

        var build = (await Host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(old)}")).Content.Support!;
        Assert.Equal(["1.0", "1.5"], build.Rows.Select(x => x.Version));
        Assert.All(build.Rows, x => Assert.Equal(("Quill 1", SupportState.Ended), (x.Name, x.State)));
    }

    [Fact]
    public async Task ALineLinksToItsMaker()
    {
        var quill = _dates.Add("Quill", "pkg:nuget/Quill", ("1", "2025-01-01"), ("2", ""), ("3", "2100-01-01"));
        (quill.PolicyLink, quill.SourceLink) = ("https://quill.example.com/support", "https://dates.example.com/quill");
        (quill.Releases[0].LatestVersion, quill.Releases[0].ReleaseNotesLink) = ("1.9", "https://quill.example.com/notes/1.9");
        var shop = AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0");
        Hub.AddComponent(shop, "Quill", "2.0", "pkg:nuget/Quill@2.0");

        var item = Assert.Single(await GetItemsAsync("?state=Ended"));
        Assert.Equal(("https://quill.example.com/support", "https://dates.example.com/quill"), (item.PolicyLink, item.SourceLink));

        var detail = (await Host.GetAsync<SupportDetail>("support-line?product=Quill&line=1")).Content;
        Assert.Equal(("1.9", "https://quill.example.com/notes/1.9"), (detail.LatestVersion, detail.NotesLink));
        Assert.Equal(new SupportSuccessor("Quill 2", null), detail.Successor);
        Assert.Null((await Host.GetAsync<SupportDetail>("support-line?product=Quill&line=2")).Content.Successor);

        var build = (await Host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(shop)}")).Content.Support!;
        Assert.All(build.Rows, x => Assert.Equal("https://quill.example.com/support", x.PolicyLink));
    }

    [Theory]
    [InlineData("""{ "name": "1.9" }""", "1.9", "https://quill.example.com/notes/1.9")]
    [InlineData("""{ "name": "1.10" }""", "1.10", null)]
    [InlineData("""{ "name": "1.10", "link": "https://own.example.com/notes" }""", "1.10", "https://own.example.com/notes")]
    public async Task TheOwnListKeepsTheLinksOfTheMaker(string latest, string version, string? notes)
    {
        await RestartWithAsync($$"""{ "result": [{ "name": "quill", "releases": [{ "name": "1", "isEol": false, "eolFrom": "2027-06-30", "latest": {{latest}} }] }] }""");
        var quill = _dates.Add("quill", "pkg:nuget/Quill", ("1", "2025-01-01"));
        quill.PolicyLink = "https://quill.example.com/support";
        (quill.Releases[0].LatestVersion, quill.Releases[0].ReleaseNotesLink) = ("1.9", "https://quill.example.com/notes/1.9");
        AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0");

        var detail = (await Host.GetAsync<SupportDetail>("support-line?product=quill&line=1")).Content;

        Assert.Equal((true, "https://quill.example.com/support", version, notes), (detail.IsOwn, detail.Summary.PolicyLink, detail.LatestVersion, detail.NotesLink));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("http://quill.example.com/support")]
    [InlineData("https://quill.example.com@other.example.com/")]
    [InlineData("/support")]
    public async Task ALinkThatIsNotSafeIsLeftOut(string link)
    {
        _dates.Add("Quill", "pkg:nuget/Quill", ("1", "2025-01-01")).PolicyLink = link;
        AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0");

        var item = Assert.Single(await GetItemsAsync());

        Assert.Equal((new DateOnly(2025, 1, 1), null), (item.LastDay, item.PolicyLink));
    }

    [Fact]
    public async Task TheOwnListWins()
    {
        await RestartWithAsync("""
            { "result": [
              { "name": "quill", "releases": [{ "name": "1", "isEol": false, "eolFrom": "2027-06-30" }] },
              { "name": "in-house", "label": "In-house platform", "identifiers": [{ "type": "purl", "id": "pkg:generic/in-house" }], "releases": [{ "name": "7", "isEol": true, "eolFrom": null }] },
              { "name": "renamed", "identifiers": [{ "type": "purl", "id": "pkg:nuget/Ink" }], "releases": [{ "name": "3", "isEol": false, "eolFrom": null }] }
            ] }
            """);
        _dates.Add("quill", "pkg:nuget/Quill", ("1", "2025-01-01"), ("2", "2025-02-01"));
        _dates.Add("ink", "pkg:nuget/Ink", ("3", "2025-01-01"));
        var shop = AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0");
        Hub.AddComponent(shop, "Quill", "2.0", "pkg:nuget/Quill@2.0");
        Hub.AddComponent(shop, "in-house", "7.1", "pkg:generic/in-house@7.1");
        Hub.AddComponent(shop, "Ink", "3.0", "pkg:nuget/Ink@3.0");

        var items = await GetItemsAsync();

        Assert.Equal(new DateOnly(2027, 6, 30), items.Single(x => (x.Product == "quill") && (x.Line == "1")).LastDay);
        // What the own list does not say still comes from the plugin
        Assert.Equal(SupportState.Ended, items.Single(x => (x.Product == "quill") && (x.Line == "2")).State);
        Assert.Equal(SupportState.Ended, items.Single(x => x.Product == "in-house").State);
        Assert.Equal(SupportState.Supported, items.Single(x => x.Product == "renamed").State);
        Assert.Equal(4, items.Count);
        Assert.True((await Host.GetAsync<SupportDetail>("support-line?product=quill&line=1")).Content.IsOwn);
        Assert.False((await Host.GetAsync<SupportDetail>("support-line?product=quill&line=2")).Content.IsOwn);
    }

    [Theory]
    [InlineData("half a file")]
    [InlineData("""{ "result": [] }""")]
    [InlineData("""{ "result": [{ "name": "quill", "releases": [{ "name": "1", "eolFrom": null }] }] }""")]
    [InlineData("""{ "schema_version": "2.0.0", "result": [{ "name": "quill", "releases": [] }] }""")]
    public async Task AnOwnListThatCannotBeReadStopsTheStart(string content)
    {
        var file = Path.Combine(_folder, "own.json");
        await File.WriteAllTextAsync(file, content, TestContext.Current.CancellationToken);

        var problem = Assert.Throws<WebHostException>(() => WebHost.Create(["--plugins", _dates.Address, .. TestHost.WithoutSignIn, "--support-dates", file]));

        Assert.Contains(file, problem.Message, StringComparison.Ordinal);
    }

    /// <summary>The editions of Windows are such lines, and end years apart.</summary>
    [Theory]
    [InlineData("2027-01-01", SupportState.NotKnown)]
    [InlineData("2034-01-01", SupportState.Supported)]
    public async Task LinesWithTheSameVersionAndOtherDatesAreNotKnown(string otherEnd, SupportState state)
    {
        var product = _dates.Add("Quill OS", null, ("24H2", "2034-01-01"), ("24H2-W", otherEnd));
        product.Releases[0].LatestVersion = product.Releases[1].LatestVersion = "10.0.26100";
        Hub.AddComponent(AddShop("Ink", "1", null), "Quill OS", "10.0.26100", null)["classifier"] = "OPERATING_SYSTEM";

        Assert.Equal(state, Assert.Single(await GetItemsAsync()).State);
    }

    /// <summary>As the wiki shows it, and for a line whose name is not the version.</summary>
    [Fact]
    public async Task AnOwnDateKeepsHowTheLineIsFound()
    {
        await RestartWithAsync("""{ "result": [{ "name": "quill-server", "releases": [{ "name": "2022", "isEol": false, "eolFrom": "2033-01-01" }] }] }""");
        var product = _dates.Add("quill-server", null, ("2022", "2031-10-14"));
        (product.Name, product.Releases[0].Name, product.Releases[0].LatestVersion) = ("Quill Server", "2022 LTSC", "10.0.20348");
        Hub.AddComponent(AddShop("Ink", "1", null), "quill-server", "10.0.20348", null)["classifier"] = "OPERATING_SYSTEM";

        var item = Assert.Single(await GetItemsAsync());

        Assert.Equal(("Quill Server 2022 LTSC", new DateOnly(2033, 1, 1)), (item.Name, item.LastDay));
    }

    [Fact]
    public async Task AnOwnListWorksWithoutAPluginAndNamesWhatItCannotFind()
    {
        await RestartWithAsync("""{ "result": [{ "name": "ubuntu", "category": "os", "releases": [{ "name": "22.04", "isEol": false, "eolFrom": "2032-04-30" }] }, { "name": "lost", "releases": [{ "name": "1", "isEol": true, "eolFrom": null }] }] }""");
        Hub.AddComponent(AddShop("Ink", "1", null), "ubuntu", "22.04", null)["classifier"] = "OPERATING_SYSTEM";

        var answer = await Host.GetAsync<SupportList>("support");

        Assert.Equal(new DateOnly(2032, 4, 30), Assert.Single(answer.Content.Items).LastDay);
        Assert.Contains("never found, because nothing identifies them: lost.", Assert.Single(answer.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnOwnDateCountsAlsoForAPackageOfADistribution()
    {
        await RestartWithAsync("""{ "result": [{ "name": "agent", "identifiers": [{ "type": "purl", "id": "pkg:deb/ubuntu/agent" }], "releases": [{ "name": "7", "isEol": true, "eolFrom": null }] }] }""");
        AddShop("agent", "7.1", "pkg:deb/ubuntu/agent@7.1");

        Assert.Equal(SupportState.Ended, Assert.Single(await GetItemsAsync()).State);
    }

    [Fact]
    public async Task ThePageOfABuildSaysThatTheDatesAreOldOrMissing()
    {
        _dates.Add("Quill", "pkg:nuget/Quill", ("1", ""));
        var shop = FakeHub.GetId(AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0"));
        Assert.Empty((await Host.GetAsync<BuildDetail>($"builds/{shop}")).Problems);

        _dates.IsFailing = true;
        Host.Time.Now += TimeSpan.FromDays(2);
        var answer = await Host.GetAsync<BuildDetail>($"builds/{shop}");

        Assert.Single(answer.Content.Support!.Rows);
        Assert.Contains("are from 2026-01-01", Assert.Single(answer.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABuildInUseWithoutAnSbomIsSaid()
    {
        _dates.Add("Quill", "pkg:nuget/Quill", ("1", ""));
        AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0");
        Hub.AddBuild("CONTAINER", "registry.example.com/dark", "1.0", tags: "env:test").Remove("lastBomImport");

        Assert.StartsWith("1 build in use has no SBOM", Assert.Single((await Host.GetAsync<SupportList>("support")).Problems), StringComparison.Ordinal);
    }

    /// <summary>One has an entry without a content, and the others have no entry at all.</summary>
    [Fact]
    public async Task WhatRunsWithoutAnEntryIsCountedToo()
    {
        _dates.Add("Quill", "pkg:nuget/Quill", ("1", ""));
        AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0");
        Hub.AddBuild("CONTAINER", "registry.example.com/dark", "1.0", tags: "env:test").Remove("lastBomImport");
        Hub.AddBuild("CONTAINER", EnvironmentFile.Shop, "2.0", tags: "env:test");
        Hub.Server.AddBundle("suite", "1", (EnvironmentFile.Shop, "2.0", [("cart", "2"), ("basket", "1")]));
        // Another kind with the same name and version is another build
        Hub.AddBuild("CONTAINER", "cart", "2", tags: "env:test").Remove("lastBomImport");
        // Without a version, and still one build
        var kettle = Hub.AddBuild("APPLICATION", "kettle", "1", tags: "env:test");
        kettle.Remove("lastBomImport");
        kettle.Remove("version");
        // Nobody runs this one
        Hub.Server.AddBundle("other", "1", (EnvironmentFile.Ingress, "3.0", [("lamp", "1")]));

        Assert.StartsWith("5 builds in use have no SBOM", Assert.Single((await Host.GetAsync<SupportList>("support")).Problems), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutDatesNothingIsKnown()
    {
        _dates.IsFailing = true;
        var shop = AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0");

        var answer = await Host.GetAsync<SupportList>("support");

        Assert.Null(answer.Content.Counts);
        Assert.Equal("The support dates are not known, because they could not be read.", Assert.Single(answer.Problems));
        Assert.Equal("Invented dates: The source has a pause.", Assert.Single(answer.Details));
        Assert.Null((await Host.GetAsync<BuildDetail>($"builds/{FakeHub.GetId(shop)}")).Content.Support);
        // The other pages do not need them
        Assert.Empty((await Host.GetAsync<Overview>("overview")).Problems);
        Assert.Equal(PluginState.Failed, (await Host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content.Single(x => x.Name == "Invented dates").State);
    }

    [Fact]
    public async Task APluginThatCannotReadItsSourceHasOldDataAndSaysWhy()
    {
        var time = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        _dates.Others.Add(new LifecyclePart { Problem = "Its dates are old." });
        _dates.Others.Add(new LifecyclePart { Failure = SourceFailures.Create($"Invented source {SourcePlugin.Key}", null, HttpStatusCode.ServiceUnavailable, time, time.AddMinutes(15)) });
        AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0");

        var status = await GetDatesAsync();

        Assert.Equal((PluginState.OldData, "Its dates are old."), (status.State, status.Reason));
        Assert.StartsWith("Plugin container ", status.Container, StringComparison.Ordinal);
        Assert.Equal(new PluginFailure { Source = "Invented source (key)", Kind = PluginFailureKind.HttpStatus, HttpStatus = 503, AttemptedAt = time, NextAttemptAt = time.AddMinutes(15) }, Assert.Single(status.Failures));
        Assert.False(status.IsAnswerMissing);

        // From the kept answer
        Host.Time.Now += TimeSpan.FromMinutes(6);
        Assert.Equal(PluginState.OldData, (await GetDatesAsync()).State);
        Assert.Equal(1, _dates.Requests);
        // The cause is still in the kept answer, and is not why the container does not answer
        await _dates.StopAsync();
        Host.Time.Now += TimeSpan.FromMinutes(6);
        status = await GetDatesAsync();
        Assert.Equal((PluginState.Failed, true), (status.State, status.IsAnswerMissing));
        Assert.Empty(status.Failures);
    }

    [Fact]
    public async Task OnlyTheFirstCausesOfAPluginAreKept()
    {
        _dates.Others.AddRange(Enumerable.Range(0, 50).Select(x => new LifecyclePart { Failure = new SourceFailure { Source = $"Source {x}" } }));
        AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0");

        var status = await GetDatesAsync();

        Assert.Equal(20, status.Failures.Count);
        // This plugin gave no words of its own, and "Nothing is missing" would be wrong
        Assert.Equal((PluginState.OldData, "It could not read a source of its own the last time."), (status.State, status.Reason));
    }

    [Fact]
    public async Task APluginThatFailedNeverLooksLikeOneWithOldDataWhileAnotherIsSlow()
    {
        var gate = new TaskCompletionSource();
        await using var slow = new SupportPlugin { Id = "slow", Gate = gate.Task };
        await slow.StartAsync();
        _dates.IsFailing = true;
        _dates.Failure = new SourceFailure { Source = "Invented source" };
        await using var host = await TestHost.StartWithAsync([_dates.Address, slow.Address]);

        var states = (await host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content.Select(x => x.State);

        Assert.DoesNotContain(PluginState.OldData, states);
        gate.SetResult();
    }

    [Fact]
    public async Task APluginThatFailsSaysWhyItsSourceCouldNotBeRead()
    {
        _dates.IsFailing = true;
        _dates.Failure = new SourceFailure { Source = "Invented source", Kind = SourceFailureKind.NoSecureConnection, HttpStatus = 7, AttemptedAt = new Timestamp { Seconds = long.MaxValue } };
        AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0");

        var status = await GetDatesAsync();

        Assert.Equal(PluginState.Failed, status.State);
        // What makes no sense is left out, and the rest stays
        Assert.Equal(new PluginFailure { Source = "Invented source", Kind = PluginFailureKind.NoSecureConnection }, Assert.Single(status.Failures));
        Assert.False(status.IsAnswerMissing);
    }

    private async Task<PluginStatus> GetDatesAsync() => (await Host.GetAsync<IReadOnlyList<PluginStatus>>("plugins")).Content.Single(x => x.Name == "Invented dates");

    [Fact]
    public async Task TheFailureOfOneOfTwoSourcesDoesNotDenyTheOther()
    {
        await using var other = new SupportPlugin { Id = "apis", IsFailing = true };
        await other.StartAsync();
        await using var host = await TestHost.StartWithAsync([_dates.Address, other.Address]);
        _dates.Add("Quill", "pkg:nuget/Quill", ("1", ""));
        host.Hub.AddComponent(host.Hub.AddBuild("CONTAINER", "registry.example.com/shop", "1.0", tags: "env:test"), "Quill", "1.0", "pkg:nuget/Quill@1.0");

        var answer = await host.GetAsync<SupportList>("support");

        Assert.Single(answer.Content.Items);
        Assert.Equal("The support dates of one source are not known, because they could not be read.", Assert.Single(answer.Problems));
    }

    [Fact]
    public async Task OldDatesStayWithTheirAge()
    {
        _dates.Add("Quill", "pkg:nuget/Quill", ("1", "2026-01-02"));
        AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0");
        Assert.Equal(SupportState.EndsSoon, Assert.Single(await GetItemsAsync()).State);

        _dates.IsFailing = true;
        Host.Time.Now += TimeSpan.FromDays(2);
        var later = await Host.GetAsync<SupportList>("support");

        // The day passed, although nobody gave a new answer
        Assert.Equal(SupportState.Ended, Assert.Single(later.Content.Items).State);
        Assert.Equal("The support dates are from 2026-01-01 12:00 UTC, because newer ones could not be read.", Assert.Single(later.Problems));
    }

    [Fact]
    public async Task DatesThatNobodyConfirmedForAMonthGetAWarning()
    {
        _dates.Add("Quill", "pkg:nuget/Quill", ("1", ""));
        _dates.Validity.ConfirmedAt = Host.Time.Now.AddDays(-31).ToTimestamp();
        AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0");

        Assert.Equal("The support dates are from 2025-12-01, so newer ones are missing.", Assert.Single((await Host.GetAsync<SupportList>("support")).Problems));
    }

    [Fact]
    public async Task ASecondPluginWithTheSameIdDoesNotHideHowOldTheDatesAre()
    {
        _dates.Validity.ConfirmedAt = Host.Time.Now.AddDays(-31).ToTimestamp();
        await using var second = new SupportPlugin();
        await second.StartAsync();
        await using var host = await TestHost.StartWithAsync([_dates.Address, second.Address]);

        var problems = (await host.GetAsync<SupportList>("support")).Problems;

        Assert.Contains("The support dates are from 2025-12-01, so newer ones are missing.", problems);
        Assert.Contains(problems, x => x.Contains("because of a mistake in the settings", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ASlowSourceDelaysOnlyThePagesThatNeedIt()
    {
        var gate = new TaskCompletionSource();
        _dates.Gate = gate.Task;
        var shop = FakeHub.GetId(AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0"));

        // The list waits for the source. A page that waited for so long too would never answer here, however slow the computer is
        Host.Services.GetRequiredService<SupportReader>().LongestWait = TimeSpan.FromMinutes(10);
        var limit = TimeSpan.FromSeconds(60);
        var list = Host.GetAsync<SupportList>("support");
        Assert.Empty((await Host.GetAsync<Overview>("overview").WaitAsync(limit, TestContext.Current.CancellationToken)).Problems);

        // These two need it, and say that it is missing
        var build = Host.GetAsync<BuildDetail>($"builds/{shop}");
        var plugins = Host.GetAsync<IReadOnlyList<PluginStatus>>("plugins");
        await Task.WhenAll(build, plugins).WaitAsync(limit, TestContext.Current.CancellationToken);
        Assert.Null((await build).Content.Support);
        Assert.Contains("still being read", Assert.Single((await build).Problems), StringComparison.Ordinal);
        Assert.Contains("still being read", (await plugins).Content.Single(x => x.Name == "Invented dates").Reason, StringComparison.Ordinal);
        Assert.False(list.IsCompleted);
        gate.SetResult();
        Assert.Empty((await list.WaitAsync(limit, TestContext.Current.CancellationToken)).Problems);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public async Task ABuildWithAGapInItsComponentsIsReadAgain(int gaps, bool isRead)
    {
        _dates.Add("Quill", "pkg:nuget/Quill", ("1", ""));
        var shop = FakeHub.GetId(AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0"));
        var attempts = 0;
        // As when one of two items with the same name is on two pages, and the other one on none
        Hub.Override = x =>
        {
            if (!x.RequestUri!.AbsolutePath.EndsWith($"/component/project/{shop}", StringComparison.Ordinal) || (++attempts > gaps))
            {
                return null;
            }

            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""[{ "uuid": "018f3f5e-5d0a-7c44-9f3b-5a7c1f0e2d11", "name": "Quill", "version": "1.0" }]""") };
            response.Headers.Add("X-Total-Count", "2");
            return response;
        };

        var answer = await Host.GetAsync<SupportList>("support");

        Assert.Equal(Math.Min(gaps + 1, 3), attempts);
        Assert.Equal(isRead ? 1 : 0, answer.Content.Items.Count);
        Assert.Equal(isRead ? [] : ["Dependency-Track sent only a part of a list."], answer.Details);
    }

    [Fact]
    public async Task ABuildThatCannotBeReadIsSaid()
    {
        _dates.Add("Quill", "pkg:nuget/Quill", ("1", ""));
        AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0");
        var broken = FakeHub.GetId(AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0", "broken"));
        Hub.Override = x => x.RequestUri!.AbsolutePath.EndsWith($"/component/project/{broken}", StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.InternalServerError) : null;

        var answer = await Host.GetAsync<SupportList>("support");

        Assert.Single(answer.Content.Items);
        Assert.StartsWith("The content of broken 1.0 could not be read", Assert.Single(answer.Problems), StringComparison.Ordinal);
        Assert.DoesNotContain("Dependency-Track", answer.Problems[0], StringComparison.Ordinal);
        Assert.Contains("Dependency-Track answered with the error 500.", Assert.Single(answer.Details), StringComparison.Ordinal);

        // Tried again before the next reading, because it can have been a short failure
        Hub.Override = _ => null;
        Host.Time.Now += HubReader.IncompleteLifetime;
        Assert.Empty((await Host.GetAsync<SupportList>("support")).Problems);
    }

    [Fact]
    public async Task WhenNoBuildCanBeReadNothingIsKnown()
    {
        _dates.Add("Quill", "pkg:nuget/Quill", ("1", ""));
        AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0");
        Hub.Override = x => x.RequestUri!.AbsolutePath.Contains("/component/project/", StringComparison.Ordinal) ? FakeHub.Refuse(HttpStatusCode.InternalServerError) : null;

        Assert.Null((await Host.GetAsync<SupportList>("support")).Content.Counts);
    }

    [Fact]
    public async Task TheContentOfABuildIsReadOnce()
    {
        _dates.Add("Quill", "pkg:nuget/Quill", ("1", ""));
        AddShop("Quill", "1.0", "pkg:nuget/Quill@1.0");
        await GetItemsAsync();

        // Longer than the components are valid, but nothing changed
        Host.Time.Now += TimeSpan.FromDays(40);
        await GetItemsAsync();

        Assert.Equal(2, _dates.Requests);
        Assert.Single(Hub.Paths, x => x.StartsWith("/v1/component/project/", StringComparison.Ordinal));
    }

    /// <summary>With support dates of the user.</summary>
    private async Task RestartWithAsync(string content)
    {
        var file = Path.Combine(_folder, "own.json");
        await File.WriteAllTextAsync(file, content, TestContext.Current.CancellationToken);
        await _host!.DisposeAsync();
        _host = await TestHost.StartWithAsync([_dates.Address], "--support-dates", file);
    }

    private int CountFileReads() => Hub.Paths.Count(x => x.EndsWith("/property", StringComparison.Ordinal));

    private JsonObject AddShop(string component, string version, string? purl, string name = "shop")
    {
        var shop = Hub.AddBuild("CONTAINER", $"registry.example.com/{name}", "1.0", latest: true, tags: "env:test");
        Hub.AddComponent(shop, component, version, purl);
        return shop;
    }

    private async Task<IReadOnlyList<SupportSummary>> GetItemsAsync(string query = "")
    {
        var answer = await Host.GetAsync<SupportList>($"support{query}");
        Assert.Empty(answer.Problems);
        return answer.Content.Items;
    }
}
