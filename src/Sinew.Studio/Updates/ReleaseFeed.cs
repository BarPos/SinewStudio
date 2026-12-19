using System.Text.Json.Nodes;

namespace Sinew.Studio.Updates;

/// <summary>A file of a GitHub release.</summary>
internal sealed record ReleaseAsset(string Name, Uri Url, long Size);

/// <summary>A Studio release on GitHub: its version (year.month.day.build), tag, page and files.</summary>
internal sealed record StudioRelease(Version Version, string Tag, Uri Page, bool PreRelease, IReadOnlyList<ReleaseAsset> Assets)
{
    /// <summary>The version as Studio shows it, such as 2026.12.20.3.</summary>
    public string Number => Version.ToString();
}

/// <summary>Reads the GitHub releases list and picks the newest Studio release.</summary>
internal static class ReleaseFeed
{
    /// <summary>Where Studio asks for its releases.</summary>
    public static readonly Uri GitHub = new("https://api.github.com/repos/BarPos/SinewStudio/releases?per_page=30");

    /// <summary>The numeric version in a tag or version text: v2026.12.20.3.a1b2c3d gives 2026.12.20.3; null when there is none.</summary>
    public static Version? ParseVersion(string text)
    {
        string[] parts = text.TrimStart('v', 'V').Split('.');
        return parts.Length >= 4 && Version.TryParse(string.Join('.', parts.Take(4)), out var version) ? version : null;
    }

    /// <summary>The releases in a GitHub API answer, without drafts and without tags that are not Studio versions.</summary>
    public static IReadOnlyList<StudioRelease> Parse(string json)
    {
        var releases = new List<StudioRelease>();
        if (JsonNode.Parse(json) is not JsonArray items)
        {
            return releases;
        }

        foreach (var item in items.OfType<JsonObject>())
        {
            if (item["draft"]?.GetValue<bool>() == true
                || item["tag_name"]?.GetValue<string>() is not { } tag
                || ParseVersion(tag) is not { } version
                || !Uri.TryCreate(item["html_url"]?.GetValue<string>(), UriKind.Absolute, out var page))
            {
                continue;
            }

            var assets = new List<ReleaseAsset>();
            foreach (var asset in (item["assets"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (asset["name"]?.GetValue<string>() is { } name
                    && Uri.TryCreate(asset["browser_download_url"]?.GetValue<string>(), UriKind.Absolute, out var url))
                {
                    assets.Add(new ReleaseAsset(name, url, asset["size"]?.GetValue<long>() ?? 0));
                }
            }

            releases.Add(new StudioRelease(version, tag, page, item["prerelease"]?.GetValue<bool>() == true, assets));
        }

        return releases;
    }

    /// <summary>The newest release that is newer than <paramref name="current"/>, or null; pre-releases only when asked for.</summary>
    public static StudioRelease? Newer(IEnumerable<StudioRelease> releases, Version current, bool preReleases)
        => releases
            .Where(r => preReleases || !r.PreRelease)
            .Where(r => r.Version > current)
            .OrderByDescending(r => r.Version)
            .FirstOrDefault();
}
