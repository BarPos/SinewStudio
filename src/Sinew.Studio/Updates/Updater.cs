using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Sinew.Studio.Updates;

/// <summary>Asks GitHub for Studio's releases, and downloads and checks the file of a new one.</summary>
internal sealed class Updater(HttpClient http, Uri feed)
{
    /// <summary>This Studio's version; 0.0.0.0 for a build from source, which never updates by itself.</summary>
    public static Version Current { get; } = ReleaseFeed.ParseVersion(StudioInfo.Version) ?? new Version(0, 0, 0, 0);

    /// <summary>The updater Studio uses: GitHub's API, with the User-Agent header GitHub requires.</summary>
    public static Updater Default { get; } = new(MakeClient(), ReleaseFeed.GitHub);

    internal static HttpClient MakeClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SinewStudio", Current.ToString()));
        return http;
    }

    /// <summary>The newest release newer than <paramref name="current"/>, or null when this is the newest.</summary>
    public async Task<StudioRelease?> CheckAsync(Version current, bool preReleases, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, feed);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ReleaseFeed.Newer(ReleaseFeed.Parse(json), current, preReleases);
    }

    /// <summary>
    /// Downloads <paramref name="asset"/> into a new temporary folder and checks it against the release's SHA256SUMS,
    /// reporting progress from 0 to 1. Returns the file's path; throws when the checksum is missing or differs.
    /// </summary>
    public async Task<string> DownloadAsync(StudioRelease release, ReleaseAsset asset, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var sums = release.Assets.FirstOrDefault(a => a.Name == "SHA256SUMS")
            ?? throw new InvalidDataException($"release {release.Number} has no SHA256SUMS, so {asset.Name} cannot be checked");
        string expected = ExpectedHash(await http.GetStringAsync(sums.Url, cancellationToken).ConfigureAwait(false), asset.Name)
            ?? throw new InvalidDataException($"SHA256SUMS of release {release.Number} does not list {asset.Name}");

        string folder = Directory.CreateTempSubdirectory("sinew-studio-update-").FullName;
        string path = Path.Combine(folder, asset.Name);
        using (var response = await http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? asset.Size;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var target = File.Create(path);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                done += read;
                if (total > 0)
                {
                    progress?.Report(Math.Min(1, (double)done / total));
                }
            }
        }

        string actual;
        await using (var file = File.OpenRead(path))
        {
            actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancellationToken).ConfigureAwait(false));
        }

        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(path);
            throw new InvalidDataException($"{asset.Name} does not match its checksum; it was not installed");
        }

        progress?.Report(1);
        return path;
    }

    /// <summary>The checksum SHA256SUMS lists for <paramref name="name"/> (lines of "hash  name"), or null.</summary>
    internal static string? ExpectedHash(string sums, string name)
    {
        foreach (string line in sums.Split('\n'))
        {
            string[] parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].TrimStart('*').Trim() == name && parts[0].Length == 64)
            {
                return parts[0];
            }
        }

        return null;
    }
}
