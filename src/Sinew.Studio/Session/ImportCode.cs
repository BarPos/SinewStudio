using System.Text;

namespace Sinew.Studio.Session;

/// <summary>The Sinew line that reads a data file into a table, for the Environment pane's Import.</summary>
internal static class ImportCode
{
    /// <summary>The reader for a file by its extension (csv, xlsx, json, ndjson, parquet or arrow); null when Sinew has none.</summary>
    public static string? ReaderFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        // read csv finds the delimiter itself: comma, semicolon, tab or bar.
        ".csv" or ".tsv" or ".txt" => "csv",
        ".xlsx" => "xlsx",
        ".json" => "json",
        ".ndjson" or ".jsonl" => "ndjson",
        ".parquet" => "parquet",
        ".arrow" or ".feather" => "arrow",
        _ => null,
    };

    /// <summary>A name for the table from the file's name: "Sales 2024.csv" gives sales_2024.</summary>
    public static string NameFor(string path)
    {
        var name = new StringBuilder();
        foreach (char c in Path.GetFileNameWithoutExtension(path).ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                name.Append(c);
            }
            else if (name.Length > 0 && name[^1] != '_')
            {
                name.Append('_');
            }
        }

        string text = name.ToString().TrimEnd('_');
        return text.Length == 0 ? "data" : char.IsAsciiLetter(text[0]) ? text : "data_" + text;
    }

    /// <summary>Whether <paramref name="name"/> can be bound: a letter, then letters, digits and _.</summary>
    public static bool IsName(string name)
        => name.Length > 0 && char.IsAsciiLetter(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>
    /// The line that binds <paramref name="name"/> to the file's rows. The path is relative to the session's folder
    /// when the file is inside it, with forward slashes, which Sinew reads on every platform.
    /// </summary>
    public static string For(string name, string path, string baseDirectory)
    {
        string reader = ReaderFor(path) ?? throw new ArgumentException($"Sinew has no reader for {path}", nameof(path));
        string full = Path.GetFullPath(path);
        string relative = Path.GetRelativePath(Path.GetFullPath(baseDirectory), full);
        string shown = relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? full : relative;
        return $"{name} = read {reader} \"{Escape(shown.Replace('\\', '/'))}\"";
    }

    private static string Escape(string text)
        => text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("{", "\\{").Replace("}", "\\}");
}
