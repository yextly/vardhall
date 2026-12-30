using System.Net;
using System.Text;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using ICSharpCode.SharpZipLib.BZip2;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yextly.Vardhall.FixedVersionsPlugin;
using Yextly.Vardhall.Hub.Tests;
using Yextly.Vardhall.Plugins.V1;

namespace Yextly.Vardhall.Plugins.Tests;

public sealed class FixedVersionsPluginTests : PluginContractTests, IDisposable
{
    private const string Ubuntu = "http://ubuntu.internal.example.com/oval";
    private const string DotNet = "http://dotnet.internal.example.com/metadata/";

    private readonly FakeSource _source = new();
    private readonly ManualTime _clock = new();

    public void Dispose() => _source.Dispose();

    private protected override Task<TestedPlugin> StartAsync() => TestedPlugin.StartAsync(
        PluginWebHost.Create([.. TestedPlugin.Options, "--ubuntu-security", Ubuntu, "--ubuntu-releases", "noble, resolute", "--dotnet-metadata", DotNet, "--dotnet-releases", "11.0"], services =>
        {
            services.AddSingleton<HttpMessageHandler>(_source);
            services.AddSingleton<TimeProvider>(_clock);
            services.AddLogging(x => x.ClearProviders());
        }),
        () => _source.Failing = "",
        _source.BlockAsync,
        "internal.example.com");

    private static Task<List<FixesPart>> ReadAsync(TestedPlugin plugin, string id = "ubuntu-security", int? days = null) =>
        TestedPlugin.ReadAsync(plugin.Fixes.GetFixes(new FixesRequest { PluginId = id, MaximumAge = days is { } age ? Duration.FromTimeSpan(TimeSpan.FromDays(age)) : null }, TestedPlugin.Headers()));

    [Fact]
    public async Task ItGivesOnlyWhatIsFixedForEverybody()
    {
        await using var plugin = await StartAsync();

        var parts = await ReadAsync(plugin);

        Assert.Equal(_clock.Now, parts[0].Validity.ConfirmedAt.ToDateTimeOffset());
        // Without what is still open, the kernel, Ubuntu Pro, and a package with one part that is still open
        Assert.Equal(
            ["ubuntu-24.04 quill CVE-2026-1 2.0-1ubuntu3.1", "ubuntu-24.04 quill CVE-2026-6 2.0-1ubuntu3.2", "ubuntu-24.04 quill CVE-2026-6 2.0-1ubuntu3.4", "ubuntu-26.04 quill CVE-2026-1 3.0-1ubuntu1"],
            parts.Where(x => x.Package != null).SelectMany(x => x.Package.Fixes.Select(f => $"{x.Package.Release} {x.Package.Name} {f.Number} {f.Version}")));
        Assert.Equal("https://ubuntu.com/security/CVE-2026-1", parts[1].Package.Fixes[0].Link);
    }

    [Fact]
    public async Task ItGivesTheReleasesOfDotNet()
    {
        await using var plugin = await StartAsync();

        var parts = await ReadAsync(plugin, "dotnet-releases");

        Assert.Equal(
            [
                "dotnet-11.0 Microsoft.NETCore.App CVE-2026-7 11.0.1", "dotnet-11.0 Microsoft.NETCore.App CVE-2026-8 11.0.0-rc.1.26425.128",
                "dotnet-11.0 Microsoft.AspNetCore.App CVE-2026-7 11.0.1-servicing.1", "dotnet-11.0 Microsoft.AspNetCore.App CVE-2026-8 11.0.0-rc.1.26425.128",
            ],
            parts.Where(x => x.Package != null).SelectMany(x => x.Package.Fixes.Select(f => $"{x.Package.Release} {x.Package.Name} {f.Number} {f.Version}")));
        Assert.Equal("https://example.com/notes", parts[1].Package.Fixes[0].Link);
    }

    /// <summary>A small file can become a very large one.</summary>
    [Fact]
    public void AFileThatBecomesTooLargeIsRefused()
    {
        var content = FakeSource.CreateOval("noble", "24.04 LTS", ("CVE-2026-1", ["quill source package in noble, is affected and has been fixed (note: '3.0-1ubuntu1')."])).Trim();
        content = content.Insert(content.LastIndexOf("</", StringComparison.Ordinal), string.Concat(Enumerable.Repeat(new string(' ', 1_000_000) + "<a/>", 5)));
        var file = FakeSource.Pack(content);
        Assert.True(file.Length < 5000);

        Assert.Equal("quill", Assert.Single(UbuntuReader.Read(file, "noble", limit: 6_000_000)).Name);
        Assert.Contains("too large", Assert.Throws<FormatException>(() => UbuntuReader.Read(file, "noble", limit: 4_000_000)).Message, StringComparison.Ordinal);
        Assert.Equal(1024 * 1024 * 1024, UbuntuReader.LargestFile);
    }

    /// <summary>The reader keeps each value as a whole, so the size of the file alone does not limit the memory.</summary>
    [Theory]
    [InlineData(1_000_000, false)]
    [InlineData(1_100_000, true)]
    public void AVeryLongValueIsRefused(int length, bool isRefused)
    {
        const string Fixed = "quill source package in noble, is affected and has been fixed (note: '3.0-1ubuntu1').";
        var file = FakeSource.Pack(FakeSource.CreateOval("noble", "24.04 LTS", ("CVE-2026-1", [Fixed, new string('a', length)])).Trim());

        if (isRefused)
        {
            Assert.Contains("too large", Assert.Throws<FormatException>(() => UbuntuReader.Read(file, "noble")).Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal("quill", Assert.Single(UbuntuReader.Read(file, "noble")).Name);
        }
    }

    /// <summary>Each of these becomes a large part of the memory, and has no long value.</summary>
    [Theory]
    [InlineData("comment")]
    [InlineData("CDATA")]
    [InlineData("instruction")]
    [InlineData("encoding")]
    [InlineData("names")]
    [InlineData("levels")]
    [InlineData("first instruction")]
    [InlineData("long release")]
    [InlineData("long number")]
    [InlineData("long name")]
    [InlineData("long version")]
    public void WhatTakesMemoryWithoutALongValueIsRefused(string kind)
    {
        var (number, name, version) = (kind == "long number" ? "CVE-2026-" + new string('1', 1000) : "CVE-2026-1001", kind == "long name" ? new string('q', 1000) : "quill", kind == "long version" ? new string('3', 1000) : "3.0-1ubuntu1");
        var content = FakeSource.CreateOval("noble", (kind == "long release" ? new string('2', 1000) : "24") + ".04 LTS", (number, [$"{name} source package in noble, is affected and has been fixed (note: '{version}')."])).Trim();
        var many = new string('<', 2_000_000);
        var part = kind switch
        {
            "comment" => $"<!--{many}-->",
            "CDATA" => $"<![CDATA[{many}]]>",
            "instruction" => $"<?x {many}?>",
            "encoding" => $"<a b=\"{new string('\u3C3C', 1_000_000)}\" />",
            "names" => string.Concat(Enumerable.Range(0, 3).Select(x => $"<{new string((char)('a' + x), 500_000)} />")),
            "levels" => string.Concat(Enumerable.Repeat("<a>", 200)) + string.Concat(Enumerable.Repeat("</a>", 200)),
            _ => "",
        };
        content = content.Insert(content.LastIndexOf("</", StringComparison.Ordinal), part);
        if (kind == "first instruction")
        {
            content = $"<?x > {many}?>" + content[content.IndexOf("<oval_definitions", StringComparison.Ordinal)..];
        }

        var file = kind == "encoding" ? FakeSource.Pack(Encoding.Unicode.GetBytes(content.Replace("utf-8", "utf-16", StringComparison.OrdinalIgnoreCase))) : FakeSource.Pack(content);

        Assert.Throws<FormatException>(() => UbuntuReader.Read(file, "noble"));
    }

    [Theory]
    [InlineData("status")]
    [InlineData("not packed")]
    [InlineData("cut")]
    [InlineData("another release")]
    [InlineData("no fix")]
    public async Task OneReleaseThatFailsHidesNoOther(string problem)
    {
        _source.Failing = problem == "status" ? "noble" : null;
        _source.Noble = problem switch
        {
            "not packed" => "<html>"u8.ToArray(),
            "cut" => _source.Noble[..(_source.Noble.Length / 2)],
            "another release" => _source.Resolute,
            "no fix" => FakeSource.Pack(FakeSource.CreateOval("noble", "24.04", ("CVE-2026-2", ["quill source package in noble, might be affected and may need fixing."]))),
            _ => _source.Noble,
        };
        await using var plugin = await StartAsync();

        var parts = await ReadAsync(plugin);

        Assert.Equal(DailySource.PauseAfterFailure, parts[0].Validity.ValidFor.ToTimeSpan());
        var text = Assert.Single(parts, x => x.PartCase == FixesPart.PartOneofCase.Problem).Problem;
        Assert.Contains("Ubuntu security data for noble", text, StringComparison.Ordinal);
        Assert.DoesNotContain("example.com", text, StringComparison.Ordinal);
        var failure = Assert.Single(parts, x => x.PartCase == FixesPart.PartOneofCase.Failure).Failure;
        Assert.Equal(("Ubuntu security data for noble", problem == "status" ? SourceFailureKind.HttpStatus : SourceFailureKind.UnusableAnswer), (failure.Source, failure.Kind));
        Assert.Equal("ubuntu-26.04", Assert.Single(parts, x => x.Package != null).Package.Release);
    }

    [Fact]
    public async Task TheLastGoodFixesStayWithTheirAge()
    {
        await using var plugin = await StartAsync();
        await ReadAsync(plugin);
        var firstTime = _clock.Now;

        _source.Failing = "noble";
        _clock.Now += DailySource.Lifetime;
        var parts = await ReadAsync(plugin);

        Assert.Equal(firstTime, parts[0].Validity.ConfirmedAt.ToDateTimeOffset());
        Assert.Contains("Its fixes are from 2026-01-01.", parts[1].Problem, StringComparison.Ordinal);
        Assert.Equal(2, parts.Count(x => x.Package != null));
    }

    [Fact]
    public async Task FixesThatNobodyConfirmedForAWeekAreLeftOut()
    {
        await using var plugin = await StartAsync();
        await ReadAsync(plugin);
        _source.Failing = "noble";
        _clock.Now += FixesAge.Default - TimeSpan.FromMinutes(5);
        var last = await ReadAsync(plugin);
        Assert.Equal(2, last.Count(x => x.Package != null));
        // Later the hub would leave out both releases, because it knows only one age
        Assert.Equal(TimeSpan.FromMinutes(5), last[0].Validity.ValidFor.ToTimeSpan());

        _clock.Now += DailySource.PauseAfterFailure;
        var parts = await ReadAsync(plugin);

        // The other release is current, so it still counts
        Assert.Equal("ubuntu-26.04", Assert.Single(parts, x => x.Package != null).Package.Release);
        Assert.True(_clock.Now - parts[0].Validity.ConfirmedAt.ToDateTimeOffset() < DailySource.Lifetime);
        Assert.Contains("too old", parts[1].Problem, StringComparison.Ordinal);
        Assert.Equal(503, parts[2].Failure.HttpStatus);

        _source.Failing = "oval";
        _clock.Now += FixesAge.Default + DailySource.Lifetime;
        var all = await Assert.ThrowsAsync<RpcException>(() => ReadAsync(plugin));
        Assert.Equal(StatusCode.Unavailable, all.StatusCode);
        Assert.Equal(503, SourceFailures.Read(all.Trailers)!.HttpStatus);
    }

    [Theory]
    // One release was confirmed 1 day ago, and the other one 4 days ago
    [InlineData(4, 3, false)]
    [InlineData(4, 5, true)]
    [InlineData(4, null, true)]
    [InlineData(8, null, false)]
    [InlineData(8, 14, true)]
    public async Task TheQuestionSaysHowOldFixesCanBe(int age, int? days, bool isUsed)
    {
        await using var plugin = await StartAsync();
        await ReadAsync(plugin);
        _source.Failing = "noble";
        _clock.Now += TimeSpan.FromDays(age - 1);
        await ReadAsync(plugin, days: 30);
        _source.Failing = "oval";
        _clock.Now += TimeSpan.FromDays(1);

        var parts = await ReadAsync(plugin, days: days);

        Assert.Equal(isUsed ? ["ubuntu-24.04", "ubuntu-26.04"] : ["ubuntu-26.04"], parts.Where(x => x.Package != null).Select(x => x.Package.Release).Distinct());
        Assert.Equal(!isUsed, parts.Any(x => x.HasProblem && x.Problem.Contains("noble", StringComparison.Ordinal) && x.Problem.Contains("too old", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task OneMakerThatFailsDoesNotStopTheOther()
    {
        _source.Failing = "oval";
        await using var plugin = await StartAsync();

        Assert.Equal(StatusCode.Unavailable, (await Assert.ThrowsAsync<RpcException>(() => ReadAsync(plugin))).StatusCode);
        Assert.Equal(2, (await ReadAsync(plugin, "dotnet-releases")).Count(x => x.Package != null));
    }

    [Theory]
    [InlineData("--ubuntu-security", "security.example.com")]
    [InlineData("--dotnet-metadata", "https://user:password@example.com/")]
    [InlineData("--ubuntu-releases", "24.04")]
    [InlineData("--ubuntu-releases", "noble/../x")]
    [InlineData("--ubuntu-releases", ",")]
    [InlineData("--dotnet-releases", "eleven")]
    public void AWrongOptionStopsTheStart(string option, string value) => Assert.Throws<PluginException>(() => PluginWebHost.Create([.. TestedPlugin.Options, option, value]));

    private sealed class FakeSource : HttpMessageHandler
    {
        private const string Releases = """
            {
              "channel-version": "11.0",
              "releases": [
                { "release-notes": "https://example.com/notes", "cve-list": [{ "cve-id": "CVE-2026-7" }], "runtime": { "version": "11.0.1" }, "aspnetcore-runtime": { "version": "11.0.1-servicing.1" } },
                { "cve-list": [{ "cve-id": "CVE-2026-9" }], "runtime": null },
                { "cve-list": null, "runtime": { "version": "11.0.0" }, "aspnetcore-runtime": { "version": "11.0.0" } },
                { "cve-list": [{ "cve-id": "CVE-2026-8" }], "runtime": { "version": "11.0.0-rc.1.26425.128" }, "aspnetcore-runtime": { "version": "11.0.0-rc.1.26425.128" } }
              ]
            }
            """;

        private readonly TaskCompletionSource _isGivenUp = new();
        private bool _isBlocked;

        /// <summary>A part of the addresses that fail. Null for none, and empty for all.</summary>
        public string? Failing { get; set; }

        public byte[] Noble { get; set; } = Pack(CreateOval(
            "noble",
            "24.04 LTS",
            ("CVE-2026-1", ["quill source package in noble, is affected and has been fixed (note: '2.0-1ubuntu3.1')."]),
            ("CVE-2026-2", ["quill source package in noble, might be affected and may need fixing."]),
            ("CVE-2026-3", ["linux kernel in noble was vulnerable but has been fixed (note: '6.8.0-1')."]),
            ("CVE-2026-4", ["quill source package in esm-apps/noble, is affected and has been fixed (note: '2.0-1ubuntu3.1+esm1')."]),
            ("CVE-2026-5", ["quill source package in noble, is affected and has been fixed (note: '2.0-1ubuntu3.1').", "quill source package in noble, might be affected and may need fixing."]),
            ("CVE-2026-6", ["quill source package in noble, is affected and has been fixed (note: '2.0-1ubuntu3.2').", "quill source package in noble, is affected and has been fixed (note: '2.0-1ubuntu3.4')."])));

        public byte[] Resolute { get; } = Pack(CreateOval("resolute", "26.04 LTS", ("CVE-2026-1", ["quill source package in resolute, is affected and has been fixed (note: '3.0-1ubuntu1')."])));

        /// <summary>With the names and sentences of the files of Canonical.</summary>
        public static string CreateOval(string codename, string release, params (string Number, string[] Statements)[] definitions) => $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <oval_definitions xmlns="http://oval.mitre.org/XMLSchema/oval-definitions-5">
              <definitions>
                <definition class="inventory" id="oval:com.ubuntu.{codename}:def:100" version="1"><metadata><title>Check that Ubuntu is installed.</title></metadata><criteria><criterion test_ref="t" comment="The host is part of the unix family." /></criteria></definition>
                {string.Concat(definitions.Select(x => $"""<definition class="vulnerability"><metadata><title>{x.Number} on Ubuntu {release} ({codename}) - medium.</title><description>Invented</description></metadata><criteria><criteria operator="OR">{string.Concat(x.Statements.Select(s => $"""<criterion test_ref="t" comment="{s}" />"""))}</criteria></criteria></definition>"""))}
              </definitions>
            </oval_definitions>
            """;

        public static byte[] Pack(string text) => Pack(Encoding.UTF8.GetBytes(text));

        public static byte[] Pack(byte[] content)
        {
            using var result = new MemoryStream();
            using (var stream = new BZip2OutputStream(result) { IsStreamOwner = false })
            {
                stream.Write(content);
            }

            return result.ToArray();
        }

        public Task BlockAsync()
        {
            _isBlocked = true;
            return _isGivenUp.Task;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_isBlocked)
            {
                await using var registration = cancellationToken.Register(() => _isGivenUp.TrySetResult());
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            var address = request.RequestUri!.AbsoluteUri;
            byte[] content = address switch
            {
                $"{Ubuntu}/com.ubuntu.noble.cve.oval.xml.bz2" => Noble,
                $"{Ubuntu}/com.ubuntu.resolute.cve.oval.xml.bz2" => Resolute,
                $"{DotNet}11.0/releases.json" => Encoding.UTF8.GetBytes(Releases),
                _ => throw new InvalidOperationException($"Nobody should ask {address}."),
            };
            return (Failing != null) && address.Contains(Failing, StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
        }
    }
}
