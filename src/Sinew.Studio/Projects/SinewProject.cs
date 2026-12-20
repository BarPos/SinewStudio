using System.Text;

namespace Sinew.Studio.Projects;

/// <summary>A task from <c>[tasks]</c> in sinew.toml: its name and the sinew commands it runs.</summary>
internal sealed record ProjectTask(string Name, string Command);

/// <summary>
/// What Studio needs from a project's sinew.toml: its name, entry, tasks and solution members. Studio reads the file
/// itself (only these keys); <c>sinew</c> stays the judge of everything else in it.
/// </summary>
internal sealed record SinewProject(string Folder, string Name, string? Entry, IReadOnlyList<ProjectTask> Tasks, IReadOnlyList<string> Members, bool IsSolution)
{
    public const string FileName = "sinew.toml";

    /// <summary>The project's tests folder, whether or not it exists.</summary>
    public string TestsFolder => Path.Combine(Folder, "tests");

    /// <summary>
    /// Reads the sinew.toml in <paramref name="folder"/>. A folder without one but with a tests folder is still a
    /// project, so its tests can run; any other folder is not.
    /// </summary>
    public static SinewProject? Load(string? folder)
    {
        if (folder is null || !Directory.Exists(folder))
        {
            return null;
        }

        string file = Path.Combine(folder, FileName);
        if (!File.Exists(file))
        {
            return Directory.Exists(Path.Combine(folder, "tests"))
                ? new SinewProject(folder, Path.GetFileName(folder), null, [], [], false)
                : null;
        }

        string text;
        try
        {
            text = File.ReadAllText(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return Parse(folder, text);
    }

    /// <summary>
    /// The project folder whose settings Sinew uses for a script in <paramref name="folder"/>: the nearest folder at
    /// or above it with a sinew.toml, or null when that file is a solution's or there is none (as sinew does).
    /// </summary>
    public static string? ProjectFolderOf(string folder)
    {
        for (var dir = new DirectoryInfo(Path.GetFullPath(folder)); dir is not null; dir = dir.Parent)
        {
            string file = Path.Combine(dir.FullName, FileName);
            if (File.Exists(file))
            {
                try
                {
                    return Parse(dir.FullName, File.ReadAllText(file)).IsSolution ? null : dir.FullName;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return null;
                }
            }
        }

        return null;
    }

    /// <summary>Reads the keys Studio uses from the text of a sinew.toml.</summary>
    internal static SinewProject Parse(string folder, string text)
    {
        string section = "";
        string? name = null, solutionName = null, entry = null;
        bool solution = false;
        var tasks = new List<ProjectTask>();
        var members = new List<string>();
        foreach (string raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            if (line[0] == '[')
            {
                int end = line.IndexOf(']');
                section = end > 0 ? line[1..end].Trim() : "";
                solution |= section == "solution";
                continue;
            }

            int pos = 0;
            string? key = ReadKey(line, ref pos);
            if (key is null || pos >= line.Length || line[pos] != '=')
            {
                continue;
            }

            pos++;
            SkipSpaces(line, ref pos);
            switch (section, key)
            {
                case ("project", "name") or ("package", "name"):
                    name = ReadString(line, ref pos) ?? name;
                    break;
                case ("project", "entry") or ("package", "entry"):
                    entry = ReadString(line, ref pos) ?? entry;
                    break;
                case ("solution", "name"):
                    solutionName = ReadString(line, ref pos) ?? solutionName;
                    break;
                case ("solution", "members"):
                    members.AddRange(ReadStrings(line, ref pos));
                    break;
                case ("tasks", _):
                    if (ReadString(line, ref pos) is { } command)
                    {
                        tasks.Add(new ProjectTask(key, command));
                    }

                    break;
            }
        }

        string label = name ?? solutionName ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        if (!solution && entry is null && File.Exists(Path.Combine(folder, "src", "main.snw")))
        {
            entry = "src/main.snw";
        }

        // Members may be listed over several lines, which the line-by-line reading above does not follow.
        return new SinewProject(folder, label, entry, tasks, solution ? SolutionMembers.Read(text) : members, solution);
    }

    private static void SkipSpaces(string line, ref int pos)
    {
        while (pos < line.Length && line[pos] is ' ' or '\t')
        {
            pos++;
        }
    }

    private static string? ReadKey(string line, ref int pos)
    {
        SkipSpaces(line, ref pos);
        string? key;
        if (pos < line.Length && line[pos] is '"' or '\'')
        {
            key = ReadString(line, ref pos);
        }
        else
        {
            int start = pos;
            while (pos < line.Length && (char.IsLetterOrDigit(line[pos]) || line[pos] is '_' or '-'))
            {
                pos++;
            }

            key = pos > start ? line[start..pos] : null;
        }

        SkipSpaces(line, ref pos);
        return key;
    }

    /// <summary>Reads a TOML basic ("…") or literal ('…') string at <paramref name="pos"/>; null when there is none.</summary>
    internal static string? ReadString(string line, ref int pos)
    {
        if (pos >= line.Length || line[pos] is not ('"' or '\''))
        {
            return null;
        }

        char quote = line[pos++];
        var text = new StringBuilder();
        while (pos < line.Length)
        {
            char c = line[pos++];
            if (c == quote)
            {
                return text.ToString();
            }

            if (c == '\\' && quote == '"' && pos < line.Length)
            {
                char escaped = line[pos++];
                switch (escaped)
                {
                    case 'n': text.Append('\n'); break;
                    case 't': text.Append('\t'); break;
                    case 'r': text.Append('\r'); break;
                    case 'u' when pos + 4 <= line.Length && int.TryParse(line.AsSpan(pos, 4), System.Globalization.NumberStyles.HexNumber, null, out int code):
                        text.Append((char)code);
                        pos += 4;
                        break;
                    default: text.Append(escaped); break;
                }

                continue;
            }

            text.Append(c);
        }

        return null;
    }

    private static List<string> ReadStrings(string line, ref int pos)
    {
        var values = new List<string>();
        if (pos >= line.Length || line[pos] != '[')
        {
            return values;
        }

        pos++;
        while (pos < line.Length && line[pos] != ']')
        {
            SkipSpaces(line, ref pos);
            if (ReadString(line, ref pos) is { } value)
            {
                values.Add(value);
            }
            else
            {
                pos++;
            }

            SkipSpaces(line, ref pos);
            if (pos < line.Length && line[pos] == ',')
            {
                pos++;
            }
        }

        return values;
    }
}
