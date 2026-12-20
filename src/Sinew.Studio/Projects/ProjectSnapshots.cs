using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Sinew.Studio.Projects;

/// <summary>A snapshot that <c>sinew run --snapshot</c> kept: what ran, when, and the inputs it kept.</summary>
internal sealed record SnapshotEntry(string Directory, string Name, string Script, DateTime TakenAt, IReadOnlyList<string> Arguments, IReadOnlyList<string> Files, int Queries, int PipedInputs, long Bytes)
{
    /// <summary>One line for a list, such as "3 files, 1 query, 12 KB".</summary>
    public string Inputs
    {
        get
        {
            var parts = new List<string> { Count(Files.Count, "file") };
            if (Queries > 0)
            {
                parts.Add(Queries == 1 ? "1 query" : $"{Queries} queries");
            }

            if (PipedInputs > 0)
            {
                parts.Add("piped input");
            }

            parts.Add(ProjectSnapshots.Size(Bytes));
            return string.Join(", ", parts);
        }
    }

    private static string Count(int n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";
}

/// <summary>What a run printed, and how it ended.</summary>
internal sealed record SnapshotRun(int ExitCode, IReadOnlyList<string> Lines);

/// <summary>
/// The snapshots of a project, through the bundled sinew: <c>sinew snapshots --json</c> lists them, <c>sinew run
/// --snapshot</c> takes one, <c>sinew run --replay</c> runs a script on one, and <c>sinew snapshots remove</c>
/// deletes one.
/// </summary>
internal static class ProjectSnapshots
{
    /// <summary>The message shown when the bundled sinew cannot list snapshots.</summary>
    public const string TooOld = "This version of sinew cannot list snapshots yet. Update Sinew Studio to use this pane.";

    /// <summary>Lists the snapshots of the project in <paramref name="folder"/>, newest first.</summary>
    /// <exception cref="InvalidOperationException">sinew did not answer with a list.</exception>
    public static async Task<IReadOnlyList<SnapshotEntry>> ListAsync(string folder, CancellationToken cancel = default)
    {
        var run = await RunAsync(["snapshots", "--json"], folder, cancel);
        string text = string.Join("\n", run.Lines);
        return Parse(text) ?? throw new InvalidOperationException(run.Lines.Any(l => l.Contains("unknown command", StringComparison.Ordinal)) ? TooOld : FirstLine(text));
    }

    /// <summary>Runs <paramref name="script"/> and keeps a snapshot of its inputs.</summary>
    public static Task<SnapshotRun> TakeAsync(string folder, string script, CancellationToken cancel = default)
        => RunAsync(["run", "--no-input", "--snapshot", script], folder, cancel);

    /// <summary>
    /// Runs <paramref name="script"/> (or the script the snapshot was taken of, when null) on the inputs kept in
    /// <paramref name="snapshot"/>. The note sinew prints about the replay is left out.
    /// </summary>
    public static async Task<SnapshotRun> ReplayAsync(string folder, string snapshot, string? script, CancellationToken cancel = default)
    {
        var arguments = new List<string> { "run", "--no-input", "--replay", snapshot };
        if (script is not null)
        {
            arguments.Add(script);
        }

        var run = await RunAsync(arguments, folder, cancel);
        return run with { Lines = [.. run.Lines.Where(l => !l.StartsWith("note: replaying the snapshot", StringComparison.Ordinal))] };
    }

    /// <summary>Runs <paramref name="script"/> on today's files and databases.</summary>
    public static Task<SnapshotRun> RunLiveAsync(string folder, string script, CancellationToken cancel = default)
        => RunAsync(["run", "--no-input", script], folder, cancel);

    /// <summary>Deletes a snapshot; returns sinew's message and whether it worked.</summary>
    public static async Task<(bool Ok, string Message)> RemoveAsync(string folder, string snapshot, CancellationToken cancel = default)
    {
        var run = await RunAsync(["snapshots", "remove", snapshot], folder, cancel);
        return (run.ExitCode == 0, string.Join("\n", run.Lines).Trim());
    }

    /// <summary>Reads the JSON of <c>sinew snapshots --json</c>; null when the text is not that.</summary>
    internal static IReadOnlyList<SnapshotEntry>? Parse(string text)
    {
        int start = text.IndexOf('{');
        if (start < 0)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text[start..]);
            if (!document.RootElement.TryGetProperty("snapshots", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var entries = new List<SnapshotEntry>();
            foreach (var item in list.EnumerateArray())
            {
                string directory = item.GetProperty("directory").GetString() ?? "";
                string name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : Path.GetFileName(directory);
                DateTime taken = DateTime.Parse(item.GetProperty("takenAt").GetString() ?? "", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                entries.Add(new SnapshotEntry(
                    directory,
                    name,
                    item.GetProperty("script").GetString() ?? "",
                    taken,
                    Strings(item, "arguments"),
                    Strings(item, "files"),
                    item.TryGetProperty("queries", out var q) ? q.GetInt32() : 0,
                    item.TryGetProperty("pipedInputs", out var p) ? p.GetInt32() : 0,
                    item.TryGetProperty("bytes", out var b) ? b.GetInt64() : 0));
            }

            return entries;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>A size for people, such as 12 KB.</summary>
    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.#} KB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024):0.#} MB"),
    };

    private static IReadOnlyList<string> Strings(JsonElement item, string name)
        => item.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? [.. list.EnumerateArray().Select(e => e.GetString() ?? "")]
            : [];

    private static async Task<SnapshotRun> RunAsync(IReadOnlyList<string> arguments, string folder, CancellationToken cancel)
    {
        var lines = new List<string>();
        int code = await SinewRunner.RunAsync(arguments, folder, line => { lock (lines) { lines.Add(line); } }, cancel);
        lock (lines)
        {
            return new SnapshotRun(code, [.. lines]);
        }
    }

    private static string FirstLine(string text)
    {
        string line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        return line.Length > 0 ? line : "sinew could not list the snapshots.";
    }
}

/// <summary>A line-by-line comparison of two outputs, as a unified diff shows it.</summary>
internal static class LineDiff
{
    /// <summary>One line of a comparison: ' ' in both, '-' only in the old, '+' only in the new.</summary>
    public readonly record struct Line(char Kind, string Text);

    /// <summary>The lines of <paramref name="old"/> and <paramref name="now"/>, matched up by their longest common subsequence.</summary>
    public static IReadOnlyList<Line> Compare(IReadOnlyList<string> old, IReadOnlyList<string> now)
    {
        // Lines the same at both ends need no table, which keeps the usual small change cheap.
        int head = 0;
        while (head < old.Count && head < now.Count && old[head] == now[head])
        {
            head++;
        }

        int tail = 0;
        while (tail < old.Count - head && tail < now.Count - head && old[old.Count - 1 - tail] == now[now.Count - 1 - tail])
        {
            tail++;
        }

        int n = old.Count - head - tail, m = now.Count - head - tail;
        var result = new List<Line>(old.Count + now.Count);
        for (int i = 0; i < head; i++)
        {
            result.Add(new Line(' ', old[i]));
        }

        if ((long)n * m > 4_000_000)
        {
            // Too big to match up line by line: show the middle as removed, then added.
            result.AddRange(Enumerable.Range(head, n).Select(i => new Line('-', old[i])));
            result.AddRange(Enumerable.Range(head, m).Select(j => new Line('+', now[j])));
        }
        else
        {
            var lengths = new int[n + 1, m + 1];
            for (int i = n - 1; i >= 0; i--)
            {
                for (int j = m - 1; j >= 0; j--)
                {
                    lengths[i, j] = old[head + i] == now[head + j] ? lengths[i + 1, j + 1] + 1 : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
                }
            }

            int a = 0, c = 0;
            while (a < n || c < m)
            {
                if (a < n && c < m && old[head + a] == now[head + c])
                {
                    result.Add(new Line(' ', old[head + a]));
                    a++;
                    c++;
                }
                else if (a < n && (c == m || lengths[a + 1, c] >= lengths[a, c + 1]))
                {
                    result.Add(new Line('-', old[head + a]));
                    a++;
                }
                else
                {
                    result.Add(new Line('+', now[head + c]));
                    c++;
                }
            }
        }

        for (int i = old.Count - tail; i < old.Count; i++)
        {
            result.Add(new Line(' ', old[i]));
        }

        return result;
    }

    /// <summary>The comparison as text, one line each, marked with '  ', '- ' or '+ '.</summary>
    public static string Format(IReadOnlyList<Line> lines)
    {
        var text = new StringBuilder();
        foreach (var line in lines)
        {
            text.Append(line.Kind).Append(' ').AppendLine(line.Text);
        }

        return text.ToString();
    }
}
