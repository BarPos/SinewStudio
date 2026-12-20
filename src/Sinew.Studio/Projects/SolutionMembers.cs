using System.Text;
using System.Text.RegularExpressions;

namespace Sinew.Studio.Projects;

/// <summary>
/// Adds projects to and removes them from <c>members</c> in a solution's sinew.toml, keeping the rest of the file
/// (comments, layout, other keys) as it was.
/// </summary>
internal static partial class SolutionMembers
{
    /// <summary>The sinew.toml text with <paramref name="member"/> (a folder relative to the solution) in its members.</summary>
    public static string Add(string text, string member)
    {
        member = Normalize(member);
        var members = Read(text);
        if (members.Contains(member, StringComparer.Ordinal))
        {
            return text;
        }

        members.Add(member);
        return Write(text, members);
    }

    /// <summary>The sinew.toml text without <paramref name="member"/> in its members.</summary>
    public static string Remove(string text, string member)
    {
        member = Normalize(member);
        var members = Read(text);
        return members.RemoveAll(m => Normalize(m) == member) == 0 ? text : Write(text, members);
    }

    /// <summary>The members listed in <c>[solution]</c>.</summary>
    public static List<string> Read(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        int section = Array.FindIndex(lines, l => SectionName(l) == "solution");
        if (section < 0)
        {
            return [];
        }

        for (int i = section + 1; i < lines.Length && SectionName(lines[i]) is null; i++)
        {
            if (!MembersKey().IsMatch(lines[i]))
            {
                continue;
            }

            int last = i;
            while (last < lines.Length - 1 && !ClosesList(string.Join("\n", lines[i..(last + 1)])))
            {
                last++;
            }

            return Strings(string.Join("\n", lines[i..(last + 1)]));
        }

        return [];
    }

    // The quoted strings in a list, comments left out.
    private static List<string> Strings(string text)
    {
        var values = new List<string>();
        int pos = text.IndexOf('=', StringComparison.Ordinal) + 1;
        while (pos < text.Length)
        {
            char c = text[pos];
            if (c == '#')
            {
                int end = text.IndexOf('\n', pos);
                pos = end < 0 ? text.Length : end;
            }
            else if (c is '"' or '\'' && SinewProject.ReadString(text, ref pos) is { } value)
            {
                values.Add(value);
            }
            else
            {
                pos++;
            }
        }

        return values;
    }

    /// <summary>Forward slashes and no ./ or trailing slash, as members are written.</summary>
    public static string Normalize(string member)
    {
        string path = member.Replace('\\', '/').Trim();
        while (path.StartsWith("./", StringComparison.Ordinal))
        {
            path = path[2..];
        }

        return path.TrimEnd('/');
    }

    private static string Write(string text, List<string> members)
    {
        string list = "[" + string.Join(", ", members.Select(Quote)) + "]";
        string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Split(newline).ToList();
        int section = lines.FindIndex(l => SectionName(l) == "solution");
        if (section < 0)
        {
            string head = "[solution]" + newline + "members = " + list + newline;
            return text.Length == 0 ? head : head + newline + text;
        }

        int end = lines.FindIndex(section + 1, l => SectionName(l) is not null);
        if (end < 0)
        {
            end = lines.Count;
        }

        for (int i = section + 1; i < end; i++)
        {
            var match = MembersKey().Match(lines[i]);
            if (!match.Success)
            {
                continue;
            }

            // The old list may run over several lines; it ends at the line with its closing bracket.
            int last = i;
            while (last < end - 1 && !ClosesList(string.Join("\n", lines.Skip(i).Take(last - i + 1))))
            {
                last++;
            }

            lines.RemoveRange(i, last - i + 1);
            lines.Insert(i, match.Groups["key"].Value + list);
            return string.Join(newline, lines);
        }

        // No members key yet: put it after the last key of [solution].
        int insertAt = end;
        while (insertAt > section + 1 && lines[insertAt - 1].Trim().Length == 0)
        {
            insertAt--;
        }

        lines.Insert(insertAt, "members = " + list);
        return string.Join(newline, lines);
    }

    private static bool ClosesList(string text)
    {
        int depth = 0;
        bool quoted = false;
        bool comment = false;
        char quote = '"';
        foreach (char c in text[(text.IndexOf('=', StringComparison.Ordinal) + 1)..])
        {
            if (comment)
            {
                comment = c != '\n';
            }
            else if (quoted)
            {
                quoted = c != quote;
            }
            else if (c is '"' or '\'')
            {
                quoted = true;
                quote = c;
            }
            else if (c == '#')
            {
                comment = true;
            }
            else if (c == '[')
            {
                depth++;
            }
            else if (c == ']' && --depth == 0)
            {
                return true;
            }
        }

        return false;
    }

    private static string? SectionName(string line)
    {
        string trimmed = line.Trim();
        return trimmed.StartsWith('[') && trimmed.IndexOf(']') is > 0 and var end ? trimmed[1..end].Trim() : null;
    }

    private static string Quote(string value)
    {
        var text = new StringBuilder("\"");
        foreach (char c in value)
        {
            text.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                _ => c.ToString(),
            });
        }

        return text.Append('"').ToString();
    }

    [GeneratedRegex(@"^(?<key>\s*members\s*=\s*)")]
    private static partial Regex MembersKey();
}
