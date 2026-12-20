using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sinew.Studio.Projects;

/// <summary>A dependency of the project, as <c>sinew packages --json</c> lists it.</summary>
/// <param name="Source">registry, github or path.</param>
/// <param name="Locked">The version sinew.lock pins, or null when it is not installed yet.</param>
/// <param name="Newest">The newest version the range allows, or null when it was not looked up.</param>
/// <param name="Latest">The newest version published, or null when it was not looked up.</param>
internal sealed record PackageEntry(
    string Name,
    string Module,
    string Source,
    string? Range,
    string? Path,
    string Kind,
    string? Locked,
    string? Newest,
    string? Latest,
    bool CanUpgrade,
    string Description,
    bool Approved,
    string? Problem)
{
    /// <summary>Whether it is a plugin, which runs its own program.</summary>
    public bool IsPlugin => Kind == "plugin";
}

/// <summary>A package in the registry, as <c>sinew search --json</c> lists it.</summary>
internal sealed record RegistryPackage(string Name, string Module, string Kind, string Description, string? Licence, string? Latest, IReadOnlyList<string> Versions)
{
    public bool IsPlugin => Kind == "plugin";
}

/// <summary>What sinew asked before installing a plugin: it runs its own program, so a person must allow it.</summary>
internal sealed record PluginQuestion(string Name, string Version, string? From, string? Description);

/// <summary>The outcome of sinew add, remove, install or upgrade.</summary>
/// <param name="Plugin">Set when sinew stopped because a plugin needs to be allowed; run again with yes to allow it.</param>
internal sealed record PackageOutcome(bool Success, string Output, PluginQuestion? Plugin);

/// <summary>
/// The packages of a project, through the bundled sinew: <c>sinew packages --json</c> lists the dependencies,
/// <c>sinew search --json</c> the registry, and <c>sinew add</c>, <c>remove</c>, <c>install</c> and <c>upgrade</c>
/// change them. sinew asks before it installs a plugin; Studio has no terminal for that, so it reads the question
/// from sinew's output, asks in a window, and runs the command again with --yes.
/// </summary>
internal static partial class ProjectPackages
{
    /// <summary>The message shown when the bundled sinew has no sinew packages.</summary>
    public const string TooOld = "This version of sinew cannot list packages yet. Update Sinew Studio to use this pane.";

    /// <summary>Lists the dependencies; <paramref name="offline"/> reads only sinew.toml and sinew.lock.</summary>
    /// <exception cref="InvalidOperationException">sinew did not answer with a list; the message says why.</exception>
    public static async Task<IReadOnlyList<PackageEntry>> ListAsync(string folder, bool offline = false, CancellationToken cancel = default)
    {
        var (_, text) = await RunAsync(offline ? ["packages", "--json", "--offline"] : ["packages", "--json"], folder, cancel);
        return ParsePackages(text) ?? throw new InvalidOperationException(Explain(text, "sinew could not list the packages."));
    }

    /// <summary>Lists the registry's packages whose name or description holds <paramref name="text"/> (all of them for none).</summary>
    public static async Task<IReadOnlyList<RegistryPackage>> SearchAsync(string folder, string? text, CancellationToken cancel = default)
    {
        List<string> arguments = ["search"];
        if (!string.IsNullOrWhiteSpace(text))
        {
            arguments.Add(text.Trim());
        }

        arguments.Add("--json");
        var (_, output) = await RunAsync(arguments, folder, cancel);
        return ParseSearch(output) ?? throw new InvalidOperationException(Explain(output, "sinew could not search the registry."));
    }

    /// <summary>
    /// Adds <paramref name="package"/>: a registry name or owner/repo, with an optional @range. With
    /// <paramref name="yes"/> a plugin is allowed without asking.
    /// </summary>
    public static Task<PackageOutcome> AddAsync(string folder, string package, bool yes = false, CancellationToken cancel = default)
        => ChangeAsync(folder, yes ? ["add", package.Trim(), "--yes"] : ["add", package.Trim()], cancel);

    /// <summary>Removes the dependency <paramref name="name"/>.</summary>
    public static Task<PackageOutcome> RemoveAsync(string folder, string name, CancellationToken cancel = default)
        => ChangeAsync(folder, ["remove", name], cancel);

    /// <summary>Moves <paramref name="names"/> (every dependency when empty) to the newest versions their ranges allow.</summary>
    public static Task<PackageOutcome> UpgradeAsync(string folder, IReadOnlyList<string> names, bool yes = false, CancellationToken cancel = default)
    {
        List<string> arguments = ["upgrade", .. names];
        if (yes)
        {
            arguments.Add("--yes");
        }

        return ChangeAsync(folder, arguments, cancel);
    }

    /// <summary>Installs exactly what sinew.lock lists (and adds anything new in [dependencies]).</summary>
    public static Task<PackageOutcome> InstallAsync(string folder, bool yes = false, CancellationToken cancel = default)
        => ChangeAsync(folder, yes ? ["install", "--yes"] : ["install"], cancel);

    /// <summary>Whether <paramref name="text"/> names a GitHub repository (owner/repo, with an optional @range).</summary>
    public static bool IsGitHub(string text) => GitHubName().IsMatch(text.Trim());

    internal static IReadOnlyList<PackageEntry>? ParsePackages(string text) => Parse(text, item => new PackageEntry(
        String(item, "name") ?? "",
        String(item, "module") ?? "",
        String(item, "source") ?? "registry",
        String(item, "range"),
        String(item, "path"),
        String(item, "kind") ?? "package",
        String(item, "locked"),
        String(item, "newest"),
        String(item, "latest"),
        item.TryGetProperty("canUpgrade", out var up) && up.ValueKind == JsonValueKind.True,
        String(item, "description") ?? "",
        item.TryGetProperty("approved", out var ok) && ok.ValueKind == JsonValueKind.True,
        String(item, "problem")));

    internal static IReadOnlyList<RegistryPackage>? ParseSearch(string text) => Parse(text, item => new RegistryPackage(
        String(item, "name") ?? "",
        String(item, "module") ?? "",
        String(item, "kind") ?? "package",
        String(item, "description") ?? "",
        String(item, "licence"),
        String(item, "latest"),
        item.TryGetProperty("versions", out var versions) && versions.ValueKind == JsonValueKind.Array
            ? [.. versions.EnumerateArray().Select(v => v.GetString() ?? "")]
            : []));

    /// <summary>Reads the question sinew asks before a plugin when there is no terminal, or null when it did not ask.</summary>
    internal static PluginQuestion? ParsePluginQuestion(string text)
    {
        if (!text.Contains("there is no terminal to confirm", StringComparison.Ordinal))
        {
            return null;
        }

        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var match = PluginLine().Match(lines[i].Trim());
            if (!match.Success)
            {
                continue;
            }

            string? from = null, description = null;
            for (int j = i + 1; j < lines.Length && lines[j].StartsWith("  ", StringComparison.Ordinal); j++)
            {
                string line = lines[j].Trim();
                if (line.StartsWith("from ", StringComparison.Ordinal))
                {
                    from = line[5..];
                }
                else if (!line.StartsWith("not allowed", StringComparison.Ordinal) && !line.StartsWith("allowed by", StringComparison.Ordinal))
                {
                    description ??= line;
                }
            }

            return new PluginQuestion(match.Groups["name"].Value, match.Groups["version"].Value, from, description);
        }

        return null;
    }

    private static async Task<PackageOutcome> ChangeAsync(string folder, IReadOnlyList<string> arguments, CancellationToken cancel)
    {
        var (code, text) = await RunAsync(arguments, folder, cancel);
        if (code == 0)
        {
            return new PackageOutcome(true, text.Trim(), null);
        }

        return new PackageOutcome(false, text.Contains("unknown command", StringComparison.Ordinal) ? TooOld : text.Trim(), ParsePluginQuestion(text));
    }

    private static IReadOnlyList<T>? Parse<T>(string text, Func<JsonElement, T> read)
    {
        int start = text.IndexOf('{');
        if (start < 0)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text[start..]);
            if (!document.RootElement.TryGetProperty("packages", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            return [.. list.EnumerateArray().Select(read)];
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string? String(JsonElement item, string name)
        => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Explain(string text, string fallback)
    {
        if (text.Contains("unknown command", StringComparison.Ordinal))
        {
            return TooOld;
        }

        string line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        return line.Length > 0 ? line : fallback;
    }

    private static async Task<(int Code, string Text)> RunAsync(IReadOnlyList<string> arguments, string folder, CancellationToken cancel)
    {
        var lines = new List<string>();
        int code = await SinewRunner.RunAsync(arguments, folder, line => { lock (lines) { lines.Add(line); } }, cancel);
        lock (lines)
        {
            return (code, string.Join("\n", lines));
        }
    }

    [GeneratedRegex(@"^(?<name>\S+) (?<version>\S+) is a plugin: it runs its own program on this computer\.$")]
    private static partial Regex PluginLine();

    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?/[A-Za-z0-9._-]+(@\S+)?$")]
    private static partial Regex GitHubName();
}
