using System.Text;

namespace Sinew.Studio.Projects;

/// <summary>
/// Reads and changes single keys of a sinew.toml in place, so that the rest of the file (comments, order, blank
/// lines) stays as the person wrote it. Only plain tables (<c>[name]</c>) and <c>key = value</c> lines are
/// understood; a value may run over several lines when it is an array or inline table.
/// </summary>
internal static class TomlEdit
{
    /// <summary>One key of a table: its name and its value as written in the file (without a trailing comment).</summary>
    internal sealed record Entry(string Key, string Raw);

    /// <summary>The keys of <paramref name="table"/>, in file order.</summary>
    public static IReadOnlyList<Entry> Entries(string text, string table)
    {
        var lines = Lines(text);
        var entries = new List<Entry>();
        if (FindTable(lines, table) is not { } start)
        {
            return entries;
        }

        for (int i = start + 1; i < lines.Count && !IsHeader(lines[i]); i++)
        {
            if (ParseKeyLine(lines, i) is { } found)
            {
                entries.Add(new Entry(found.Key, found.Raw));
                i = found.LastLine;
            }
        }

        return entries;
    }

    /// <summary>The value of <paramref name="key"/> in <paramref name="table"/> as written, or null when it is not there.</summary>
    public static string? Get(string text, string table, string key)
        => Entries(text, table).FirstOrDefault(e => e.Key == key)?.Raw;

    /// <summary>The value of <paramref name="key"/> when it is a string, or null.</summary>
    public static string? GetString(string text, string table, string key)
        => Get(text, table, key) is { } raw ? Unquote(raw) : null;

    /// <summary>The value of <paramref name="key"/> when it is true or false, or null.</summary>
    public static bool? GetBool(string text, string table, string key)
        => Get(text, table, key) switch { "true" => true, "false" => false, _ => null };

    /// <summary>Whether the file has the table <paramref name="table"/>.</summary>
    public static bool HasTable(string text, string table) => FindTable(Lines(text), table) is not null;

    /// <summary>
    /// Sets <paramref name="key"/> in <paramref name="table"/> to <paramref name="raw"/> (a TOML value, such as
    /// <c>"text"</c> or <c>true</c>), or removes the key when <paramref name="raw"/> is null. A missing key goes after
    /// the table's last key; a missing table goes at the end of the file. A comment after the old value is kept.
    /// </summary>
    public static string Set(string text, string table, string key, string? raw)
    {
        string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = Lines(text);
        bool endsWithNewline = text.Length == 0 || text.EndsWith('\n');
        int? start = FindTable(lines, table);
        if (start is null)
        {
            if (raw is null)
            {
                return text;
            }

            while (lines.Count > 0 && lines[^1].Trim().Length == 0)
            {
                lines.RemoveAt(lines.Count - 1);
            }

            if (lines.Count > 0)
            {
                lines.Add("");
            }

            lines.Add($"[{table}]");
            lines.Add($"{KeyText(key)} = {raw}");
            return string.Join(newline, lines) + newline;
        }

        int lastKeyLine = start.Value;
        for (int i = start.Value + 1; i < lines.Count && !IsHeader(lines[i]); i++)
        {
            if (ParseKeyLine(lines, i) is not { } found)
            {
                continue;
            }

            if (found.Key == key)
            {
                lines.RemoveRange(i, found.LastLine - i + 1);
                if (raw is not null)
                {
                    string comment = found.Comment is { Length: > 0 } c ? "  " + c : "";
                    lines.Insert(i, $"{found.Prefix}{raw}{comment}");
                }

                return Join(lines, newline, endsWithNewline);
            }

            lastKeyLine = found.LastLine;
            i = found.LastLine;
        }

        if (raw is null)
        {
            return text;
        }

        lines.Insert(lastKeyLine + 1, $"{KeyText(key)} = {raw}");
        return Join(lines, newline, endsWithNewline);
    }

    /// <summary>A TOML basic string holding <paramref name="value"/>.</summary>
    public static string Quote(string value)
    {
        var text = new StringBuilder("\"");
        foreach (char c in value)
        {
            switch (c)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\t': text.Append("\\t"); break;
                default:
                    if (char.IsControl(c))
                    {
                        text.Append($"\\u{(int)c:X4}");
                    }
                    else
                    {
                        text.Append(c);
                    }

                    break;
            }
        }

        return text.Append('"').ToString();
    }

    /// <summary>The text of a TOML string value, or null when <paramref name="raw"/> is not a single string.</summary>
    public static string? Unquote(string raw)
    {
        int pos = 0;
        string? value = SinewProject.ReadString(raw, ref pos);
        return value is not null && pos == raw.Length ? value : null;
    }

    /// <summary>Whether <paramref name="key"/> can be written without quotes.</summary>
    public static bool IsBareKey(string key) => key.Length > 0 && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    private static string KeyText(string key) => IsBareKey(key) ? key : Quote(key);

    private static List<string> Lines(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines;
    }

    private static string Join(List<string> lines, string newline, bool endsWithNewline)
        => string.Join(newline, lines) + (endsWithNewline ? newline : "");

    private static bool IsHeader(string line)
    {
        string trimmed = line.TrimStart();
        return trimmed.StartsWith('[');
    }

    private static int? FindTable(List<string> lines, string table)
    {
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i].Trim();
            if (line.StartsWith('[') && !line.StartsWith("[[", StringComparison.Ordinal))
            {
                int end = line.IndexOf(']');
                if (end > 0 && line[1..end].Trim() == table)
                {
                    return i;
                }
            }
        }

        return null;
    }

    private sealed record KeyLine(string Key, string Prefix, string Raw, string? Comment, int LastLine);

    /// <summary>Reads the <c>key = value</c> starting at line <paramref name="index"/>, following a value over more lines.</summary>
    private static KeyLine? ParseKeyLine(List<string> lines, int index)
    {
        string line = lines[index];
        string trimmed = line.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] == '#')
        {
            return null;
        }

        string indent = line[..(line.Length - trimmed.Length)];
        int pos = 0;
        string? key;
        if (trimmed[0] is '"' or '\'')
        {
            key = SinewProject.ReadString(trimmed, ref pos);
        }
        else
        {
            while (pos < trimmed.Length && (char.IsAsciiLetterOrDigit(trimmed[pos]) || trimmed[pos] is '_' or '-' or '.'))
            {
                pos++;
            }

            key = pos > 0 ? trimmed[..pos] : null;
        }

        if (key is null)
        {
            return null;
        }

        while (pos < trimmed.Length && trimmed[pos] is ' ' or '\t')
        {
            pos++;
        }

        if (pos >= trimmed.Length || trimmed[pos] != '=')
        {
            return null;
        }

        pos++;
        while (pos < trimmed.Length && trimmed[pos] is ' ' or '\t')
        {
            pos++;
        }

        // The key, the = and the spaces up to the value, as written, so a changed value keeps their alignment.
        string prefix = indent + trimmed[..pos];
        if (prefix.EndsWith('='))
        {
            prefix += " ";
        }

        // Gather the value up to a comment, across lines while brackets or braces stay open.
        var value = new StringBuilder();
        string? comment = null;
        int depth = 0;
        int last = index;
        string current = trimmed;
        while (true)
        {
            char quote = '\0';
            for (; pos < current.Length; pos++)
            {
                char c = current[pos];
                if (quote != '\0')
                {
                    value.Append(c);
                    if (c == '\\' && quote == '"' && pos + 1 < current.Length)
                    {
                        value.Append(current[++pos]);
                    }
                    else if (c == quote)
                    {
                        quote = '\0';
                    }

                    continue;
                }

                if (c is '"' or '\'')
                {
                    quote = c;
                }
                else if (c == '#')
                {
                    comment = current[pos..].TrimEnd();
                    break;
                }
                else if (c is '[' or '{')
                {
                    depth++;
                }
                else if (c is ']' or '}')
                {
                    depth--;
                }

                value.Append(c);
            }

            if (depth <= 0 || last + 1 >= lines.Count || IsHeader(lines[last + 1]) && depth <= 0)
            {
                break;
            }

            last++;
            current = lines[last];
            pos = 0;
            value.Append('\n');
            if (comment is not null)
            {
                comment = null;
            }
        }

        return new KeyLine(key, prefix, value.ToString().Trim(), depth <= 0 && last == index ? comment : null, last);
    }
}
