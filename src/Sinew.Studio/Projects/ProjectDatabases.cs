using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Sinew.Studio.Projects;

/// <summary>A database named under [databases] in sinew.toml, as <c>sinew sql --json</c> lists it.</summary>
internal sealed record DatabaseEntry(string Name, string Kind, string Connection, IReadOnlyList<string> MissingSecrets, string? Error);

/// <summary>A column of a database table, with the database's own type name.</summary>
internal sealed record DatabaseColumn(string Name, string Type);

/// <summary>A table or view of a database; <see cref="Schema"/> is null for SQLite.</summary>
internal sealed record DatabaseTableEntry(string? Schema, string Name, string Kind, IReadOnlyList<DatabaseColumn> Columns)
{
    /// <summary>The name as a list shows it: schema.table for PostgreSQL, the table for SQLite.</summary>
    public string Shown => Schema is { } schema ? schema + "." + Name : Name;

    /// <summary>The table's name for a query, quoted so any name works.</summary>
    public string Quoted => (Schema is { } schema ? ProjectDatabases.QuoteIdentifier(schema) + "." : "") + ProjectDatabases.QuoteIdentifier(Name);
}

/// <summary>Rows kept by <c>read sql … cache</c>.</summary>
internal sealed record CachedQueryEntry(string File, string Database, string Query, DateTime CachedAt, long Rows, long Bytes);

/// <summary>
/// The databases of a project, through the bundled sinew: <c>sinew sql --json</c> lists them, <c>sinew sql tables
/// --json</c> lists the tables of one, and <c>sinew sql cache</c> lists or clears the queries kept by
/// <c>read sql … cache</c>.
/// </summary>
internal static class ProjectDatabases
{
    /// <summary>The message shown when the bundled sinew has no sinew sql.</summary>
    public const string TooOld = "This version of sinew cannot list databases yet. Update Sinew Studio to use this pane.";

    /// <summary>Lists the databases of the project in <paramref name="folder"/>.</summary>
    /// <exception cref="InvalidOperationException">sinew did not answer with a list.</exception>
    public static async Task<IReadOnlyList<DatabaseEntry>> ListAsync(string folder, CancellationToken cancel = default)
    {
        var (_, text) = await RunAsync(["sql", "--json"], folder, cancel);
        return ParseDatabases(text) ?? throw new InvalidOperationException(Explain(text, "sinew could not list the databases."));
    }

    /// <summary>Lists the tables and views of the database <paramref name="name"/>.</summary>
    /// <exception cref="InvalidOperationException">sinew could not list them; the message says why.</exception>
    public static async Task<IReadOnlyList<DatabaseTableEntry>> TablesAsync(string folder, string name, CancellationToken cancel = default)
    {
        var (_, text) = await RunAsync(["sql", "tables", name, "--json"], folder, cancel);
        return ParseTables(text) ?? throw new InvalidOperationException(Explain(text, $"sinew could not list the tables of {name}."));
    }

    /// <summary>Lists the queries kept by read sql … cache, newest first.</summary>
    public static async Task<IReadOnlyList<CachedQueryEntry>> CacheAsync(string folder, CancellationToken cancel = default)
    {
        var (_, text) = await RunAsync(["sql", "cache", "--json"], folder, cancel);
        return ParseCache(text) ?? throw new InvalidOperationException(Explain(text, "sinew could not list the cached queries."));
    }

    /// <summary>Deletes every cached query; returns sinew's message.</summary>
    public static async Task<string> ClearCacheAsync(string folder, CancellationToken cancel = default)
    {
        var (_, text) = await RunAsync(["sql", "cache", "clear"], folder, cancel);
        return text.Trim();
    }

    /// <summary>A line of Sinew that reads the first rows of <paramref name="table"/>, such as show read sql shop "select * from \"sales\" limit 1000".</summary>
    public static string ReadCode(string database, DatabaseTableEntry table, int limit = 1000)
        => $"read sql {database} \"{SinewText($"select * from {table.Quoted} limit {limit.ToString(CultureInfo.InvariantCulture)}")}\"";

    /// <summary>Quotes a name for SQL: "name", with any " doubled.</summary>
    public static string QuoteIdentifier(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>Escapes text for a Sinew string: \, " and braces.</summary>
    public static string SinewText(string text)
    {
        var sb = new StringBuilder(text.Length + 8);
        foreach (char c in text)
        {
            if (c is '\\' or '"' or '{' or '}')
            {
                sb.Append('\\');
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    internal static IReadOnlyList<DatabaseEntry>? ParseDatabases(string text) => Parse(text, "databases", item => new DatabaseEntry(
        item.GetProperty("name").GetString() ?? "",
        item.TryGetProperty("kind", out var k) ? k.GetString() ?? "" : "",
        item.TryGetProperty("connection", out var c) ? c.GetString() ?? "" : "",
        Strings(item, "missingSecrets"),
        item.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null));

    internal static IReadOnlyList<DatabaseTableEntry>? ParseTables(string text) => Parse(text, "tables", item => new DatabaseTableEntry(
        item.TryGetProperty("schema", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null,
        item.GetProperty("name").GetString() ?? "",
        item.TryGetProperty("kind", out var k) ? k.GetString() ?? "table" : "table",
        item.TryGetProperty("columns", out var columns) && columns.ValueKind == JsonValueKind.Array
            ? [.. columns.EnumerateArray().Select(col => new DatabaseColumn(col.GetProperty("name").GetString() ?? "", col.TryGetProperty("type", out var t) ? t.GetString() ?? "" : ""))]
            : []));

    internal static IReadOnlyList<CachedQueryEntry>? ParseCache(string text) => Parse(text, "queries", item => new CachedQueryEntry(
        item.GetProperty("file").GetString() ?? "",
        item.TryGetProperty("database", out var d) ? d.GetString() ?? "" : "",
        item.TryGetProperty("query", out var q) ? q.GetString() ?? "" : "",
        DateTime.Parse(item.GetProperty("cachedAt").GetString() ?? "", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        item.TryGetProperty("rows", out var r) ? r.GetInt64() : -1,
        item.TryGetProperty("bytes", out var b) ? b.GetInt64() : 0));

    private static IReadOnlyList<T>? Parse<T>(string text, string property, Func<JsonElement, T> read)
    {
        int start = text.IndexOf('{');
        if (start < 0)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text[start..]);
            if (!document.RootElement.TryGetProperty(property, out var list) || list.ValueKind != JsonValueKind.Array)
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

    private static IReadOnlyList<string> Strings(JsonElement item, string name)
        => item.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? [.. list.EnumerateArray().Select(e => e.GetString() ?? "")]
            : [];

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
}
