using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Sinew.Studio.Updates;

namespace Sinew.Studio.Tests;

public sealed class UpdateTests
{
    private const string Feed =
        """
        [
          {"tag_name":"v2026.12.21.5.bbbbbbb","html_url":"https://github.com/BarPos/SinewStudio/releases/tag/v2026.12.21.5.bbbbbbb","draft":false,"prerelease":true,
           "assets":[{"name":"sinew-studio-2026.12.21.5.bbbbbbb-win-x64.msi","browser_download_url":"https://example.test/a.msi","size":10},
                     {"name":"sinew-studio-2026.12.21.5.bbbbbbb-win-arm64.msi","browser_download_url":"https://example.test/b.msi","size":10},
                     {"name":"sinew-studio-2026.12.21.5.bbbbbbb-osx-arm64.dmg","browser_download_url":"https://example.test/c.dmg","size":10},
                     {"name":"sinew-studio-2026.12.21.5.bbbbbbb-osx-x64.zip","browser_download_url":"https://example.test/d.zip","size":10}]},
          {"tag_name":"v2026.12.22.6.ccccccc","html_url":"https://github.com/BarPos/SinewStudio/releases/tag/v2026.12.22.6.ccccccc","draft":true,"prerelease":false,"assets":[]},
          {"tag_name":"v2026.12.20.4.aaaaaaa","html_url":"https://github.com/BarPos/SinewStudio/releases/tag/v2026.12.20.4.aaaaaaa","draft":false,"prerelease":false,"assets":[]},
          {"tag_name":"nightly","html_url":"https://github.com/BarPos/SinewStudio/releases/tag/nightly","draft":false,"prerelease":true,"assets":[]}
        ]
        """;

    [Fact]
    public void Reads_releases_without_drafts_or_foreign_tags()
    {
        var releases = ReleaseFeed.Parse(Feed);

        Assert.Equal(["2026.12.21.5", "2026.12.20.4"], releases.Select(r => r.Number));
        Assert.True(releases[0].PreRelease);
        Assert.Equal(4, releases[0].Assets.Count);
    }

    [Fact]
    public void Offers_the_newest_newer_release_and_pre_releases_only_when_asked()
    {
        var releases = ReleaseFeed.Parse(Feed);

        Assert.Equal("2026.12.21.5", ReleaseFeed.Newer(releases, new Version(2026, 12, 19, 4), preReleases: true)?.Number);
        Assert.Equal("2026.12.20.4", ReleaseFeed.Newer(releases, new Version(2026, 12, 19, 4), preReleases: false)?.Number);
        Assert.Null(ReleaseFeed.Newer(releases, new Version(2026, 12, 21, 5), preReleases: true));
        Assert.Equal(new Version(2026, 12, 19, 4), ReleaseFeed.ParseVersion("v2026.12.19.4.157bf90"));
        Assert.Equal(new Version(2026, 12, 19, 4), ReleaseFeed.ParseVersion("2026.12.19.4.157bf90"));
        Assert.Null(ReleaseFeed.ParseVersion("nightly"));
    }

    [Fact]
    public void Picks_the_file_that_updates_this_installation()
    {
        var release = ReleaseFeed.Parse(Feed)[0];

        Assert.EndsWith("win-x64.msi", new Installation(InstallKind.WindowsInstaller, "C:/x", "x64").AssetIn(release)!.Name, StringComparison.Ordinal);
        Assert.EndsWith("win-arm64.msi", new Installation(InstallKind.WindowsInstaller, "C:/x", "arm64").AssetIn(release)!.Name, StringComparison.Ordinal);
        Assert.EndsWith("osx-arm64.dmg", new Installation(InstallKind.MacApp, "/Applications/Sinew Studio.app/Contents/MacOS", "arm64").AssetIn(release)!.Name, StringComparison.Ordinal);
        Assert.Null(new Installation(InstallKind.MacApp, "/x", "x64").AssetIn(release));
        Assert.Null(new Installation(InstallKind.Portable, "/x", "x64").AssetIn(release));
        Assert.Equal("/Applications/Sinew Studio.app", new Installation(InstallKind.MacApp, "/Applications/Sinew Studio.app/Contents/MacOS", "arm64").AppBundle.Replace('\\', '/'));
    }

    [Fact]
    public void Knows_how_it_was_installed()
    {
        string programFiles = Path.Combine(Path.GetTempPath(), "Program Files");
        var msi = Installation.Detect(Path.Combine(programFiles, "Sinew Studio") + Path.DirectorySeparatorChar, programFiles, Architecture.Arm64);
        var app = Installation.Detect("/Applications/Sinew Studio.app/Contents/MacOS/", "", Architecture.X64);
        var zip = Installation.Detect(Path.Combine(Path.GetTempPath(), "unzipped"), programFiles, Architecture.X64);

        Assert.Equal(OperatingSystem.IsWindows() ? InstallKind.WindowsInstaller : InstallKind.Portable, msi.Kind);
        Assert.Equal("arm64", msi.Arch);
        Assert.Equal(OperatingSystem.IsMacOS() ? InstallKind.MacApp : InstallKind.Portable, app.Kind);
        Assert.Equal(InstallKind.Portable, zip.Kind);
    }

    [Fact]
    public void Checks_once_a_day_when_switched_on()
    {
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        Assert.True(new UpdateSettings().CheckDue(now));
        Assert.False(new UpdateSettings { LastCheck = now.AddHours(-2) }.CheckDue(now));
        Assert.True(new UpdateSettings { LastCheck = now.AddHours(-21) }.CheckDue(now));
        Assert.False(new UpdateSettings { Automatic = false }.CheckDue(now));
    }

    [Fact]
    public void Reads_a_checksum_from_SHA256SUMS()
    {
        string hash = new('a', 64);
        string sums = $"{new string('b', 64)}  other.zip\n{hash}  sinew-studio-x-win-x64.msi\n";

        Assert.Equal(hash, Updater.ExpectedHash(sums, "sinew-studio-x-win-x64.msi"));
        Assert.Equal(hash, Updater.ExpectedHash(sums.Replace("  sinew", " *sinew", StringComparison.Ordinal), "sinew-studio-x-win-x64.msi"));
        Assert.Null(Updater.ExpectedHash(sums, "missing.msi"));
    }

    [Fact]
    public async Task Downloads_a_file_and_refuses_one_that_does_not_match()
    {
        byte[] good = "the real installer"u8.ToArray();
        var files = new Dictionary<string, byte[]>
        {
            ["/a.msi"] = good,
            ["/b.msi"] = "tampered"u8.ToArray(),
        };
        string hash = Convert.ToHexStringLower(SHA256.HashData(good));
        files["/sums"] = System.Text.Encoding.UTF8.GetBytes($"{hash}  a.msi\n{hash}  b.msi\n");
        using var http = new HttpClient(new Files(files));
        var updater = new Updater(http, new Uri("https://example.test/releases"));
        var release = new StudioRelease(new Version(2026, 12, 21, 5), "v2026.12.21.5", new Uri("https://example.test/page"), false,
        [
            new ReleaseAsset("a.msi", new Uri("https://example.test/a.msi"), good.Length),
            new ReleaseAsset("b.msi", new Uri("https://example.test/b.msi"), 8),
            new ReleaseAsset("SHA256SUMS", new Uri("https://example.test/sums"), 100),
        ]);
        var token = TestContext.Current.CancellationToken;

        string path = await updater.DownloadAsync(release, release.Assets[0], null, token);
        Assert.Equal(good, await File.ReadAllBytesAsync(path, token));
        await Assert.ThrowsAsync<InvalidDataException>(() => updater.DownloadAsync(release, release.Assets[1], null, token));
        var noSums = release with { Assets = release.Assets.Take(1).ToList() };
        await Assert.ThrowsAsync<InvalidDataException>(() => updater.DownloadAsync(noSums, noSums.Assets[0], null, token));
    }

    private sealed class Files(Dictionary<string, byte[]> files) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(files.TryGetValue(request.RequestUri!.AbsolutePath, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
