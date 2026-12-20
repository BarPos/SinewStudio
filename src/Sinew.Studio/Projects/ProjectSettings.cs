namespace Sinew.Studio.Projects;

/// <summary>How a setting is edited: free text, one of a few words, or on/off.</summary>
internal enum SettingKind
{
    Text,
    Choice,
    Switch,
}

/// <summary>One key of sinew.toml that the project settings form shows.</summary>
internal sealed record SettingField(string Table, string Key, string Label, string Help, SettingKind Kind = SettingKind.Text, string[]? Choices = null, bool ProjectOnly = false, bool SolutionOnly = false, bool Required = false, string Example = "")
{
    /// <summary>The fields, in the order the form shows them, grouped by <see cref="Group"/>.</summary>
    public static readonly SettingField[] All =
    [
        new("project", "name", "Name", "The project's name.", ProjectOnly: true, Required: true),
        new("project", "version", "Version", "The version of the project.", ProjectOnly: true, Example: "1.0.0"),
        new("project", "entry", "Entry", "The program sinew run runs.", ProjectOnly: true, Example: "src/main.snw"),
        new("solution", "name", "Name", "The solution's name.", SolutionOnly: true, Required: true),
        new("settings", "locale", "Locale", "The locale of the data. A locale with a decimal comma reads CSV files that way.", Example: "en-US"),
        new("settings", "decimal", "Decimal mark of CSV files", "auto detects it per file; it beats the locale.", SettingKind.Choice, ["auto", ",", "."]),
        new("settings", "timezone", "Time zone", "The time zone of today() and now(). Empty means the computer's.", Example: "Europe/Warsaw"),
        new("settings", "graphics", "Charts at a terminal", "How show draws charts in a terminal.", SettingKind.Choice, ["auto", "blocks", "kitty", "sixel"]),
        new("numbers", "round", "Rounding of dec(n)", "How dec(n) rounds when no round: is written.", SettingKind.Choice, ["nearest", "even", "up", "down", "zero"]),
        new("currency", "base", "Base currency", "The currency whose rate is 1.", Example: "PLN"),
        new("currency", "rates", "Exchange-rate file", "The rates that to uses when no using is written.", Example: "data/rates.csv"),
        new("rules", "strict", "Type errors stop sinew run", "Off prints them as warnings and runs the program.", SettingKind.Switch),
        new("rules", "repl_partial", "Show partial results in the console", "When a pipeline fails, show the result up to the failing step.", SettingKind.Switch),
        new("rules", "require_expect", "Programs that save files need an expect", "A program that saves a file must have at least one expect.", SettingKind.Switch),
        new("paths", "packages", "Packages folder", "Where packages are unpacked. Empty means .sinew/packages.", Example: ".sinew/packages"),
        new("paths", "build", "Build folder", "Where sinew build and sinew pack write. Empty means .sinew/build.", Example: ".sinew/build"),
    ];

    /// <summary>The page of the form the field is on.</summary>
    public string Group => Table switch
    {
        "project" or "solution" => "General",
        "paths" => "General",
        _ => "Settings",
    };
}

/// <summary>
/// The values of a sinew.toml that the project settings form edits, read from its text and written back into that
/// text one key at a time, so comments and the order of the file stay.
/// </summary>
internal sealed class ProjectSettings
{
    /// <summary>The tables of name = value pairs the form edits as lists.</summary>
    public const string Tasks = "tasks", Dependencies = "dependencies", Databases = "databases";

    private readonly string _original;

    private ProjectSettings(string text, bool solution)
    {
        _original = text;
        IsSolution = solution;
    }

    /// <summary>Whether the file is a solution's (it has [solution]).</summary>
    public bool IsSolution { get; }

    /// <summary>The value of each field: text, a choice, or "true"/"false"; empty means not set (the default).</summary>
    public Dictionary<SettingField, string> Values { get; } = [];

    /// <summary>The rows of each list table (tasks, dependencies, databases), as the person sees them.</summary>
    public Dictionary<string, List<KeyValue>> Tables { get; } = [];

    /// <summary>The solution's members, as written.</summary>
    public List<string> Members { get; } = [];

    /// <summary>The fields that apply to this file.</summary>
    public IEnumerable<SettingField> Fields => SettingField.All.Where(f => IsSolution ? !f.ProjectOnly : !f.SolutionOnly);

    /// <summary>The list tables that apply to this file.</summary>
    public IEnumerable<string> TableNames => IsSolution ? [Tasks, Databases] : [Tasks, Dependencies, Databases];

    /// <summary>A name and its value, as shown in a list: strings without their quotes.</summary>
    public sealed class KeyValue(string key, string value)
    {
        public string Key { get; set; } = key;

        public string Value { get; set; } = value;
    }

    /// <summary>The solution this project is a member of, whose settings it uses where it sets none; null when none.</summary>
    public SinewProject? Solution { get; private set; }

    /// <summary>
    /// The solution whose folder holds this project although its members do not list it, so its settings do not
    /// apply; null when there is none.
    /// </summary>
    public SinewProject? UnlistedIn { get; private set; }

    /// <summary>For a project in a solution: the solution's value of each setting it writes.</summary>
    public Dictionary<SettingField, string> Inherited { get; } = [];

    /// <summary>For a solution: the members that write their own value of each setting, by name.</summary>
    public Dictionary<SettingField, List<string>> SetByMembers { get; } = [];

    /// <summary>Reads the form's values from the text of a sinew.toml.</summary>
    /// <param name="file">The path of the file, to find the solution around a project or the members of a solution.</param>
    public static ProjectSettings Read(string text, string? file = null)
    {
        var settings = new ProjectSettings(text, TomlEdit.HasTable(text, "solution") && !TomlEdit.HasTable(text, "project"));
        foreach (var field in settings.Fields)
        {
            settings.Values[field] = Current(text, field);
        }

        foreach (string table in settings.TableNames)
        {
            settings.Tables[table] = TomlEdit.Entries(text, table).Select(e => new KeyValue(e.Key, Shown(e.Raw))).ToList();
        }

        if (settings.IsSolution)
        {
            settings.Members.AddRange(SolutionMembers.Read(text));
        }

        if (file is not null)
        {
            settings.ReadSurroundings(Path.GetDirectoryName(Path.GetFullPath(file))!);
        }

        return settings;
    }

    /// <summary>
    /// Finds what the settings of this file depend on: for a project, the solution above it (as sinew does: the
    /// nearest sinew.toml above, when it is a solution that lists the project); for a solution, its members' own values.
    /// </summary>
    public void ReadSurroundings(string folder)
    {
        Solution = UnlistedIn = null;
        Inherited.Clear();
        SetByMembers.Clear();
        if (IsSolution)
        {
            foreach (string member in Members)
            {
                string path = Path.Combine(folder, member, SinewProject.FileName);
                if (Text(path) is not { } memberText)
                {
                    continue;
                }

                string name = SinewProject.Parse(Path.GetDirectoryName(path)!, memberText).Name;
                foreach (var field in Fields.Where(f => f.Table is not ("project" or "solution")))
                {
                    if (Current(memberText, field).Length > 0)
                    {
                        (SetByMembers.TryGetValue(field, out var names) ? names : SetByMembers[field] = []).Add(name);
                    }
                }
            }

            return;
        }

        for (var dir = new DirectoryInfo(folder).Parent; dir is not null; dir = dir.Parent)
        {
            string path = Path.Combine(dir.FullName, SinewProject.FileName);
            if (Text(path) is not { } parentText)
            {
                continue;
            }

            var parent = SinewProject.Parse(dir.FullName, parentText);
            if (!parent.IsSolution)
            {
                return;
            }

            bool listed = parent.Members.Any(m => SamePath(Path.Combine(dir.FullName, m), folder));
            if (!listed)
            {
                UnlistedIn = parent;
                return;
            }

            Solution = parent;
            foreach (var field in Fields)
            {
                if (Current(parentText, field) is { Length: > 0 } value)
                {
                    Inherited[field] = value;
                }
            }

            return;
        }
    }

    private static string? Text(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool SamePath(string a, string b)
        => string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    /// <summary>What is wrong with the values, or null when they can be saved.</summary>
    public string? Problem()
    {
        foreach (var field in Fields.Where(f => f.Required))
        {
            if (string.IsNullOrWhiteSpace(Values.GetValueOrDefault(field)))
            {
                return $"{field.Label} cannot be empty.";
            }
        }

        foreach (var (table, rows) in Tables)
        {
            string what = table switch { Tasks => "task", Dependencies => "package", _ => "database" };
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                string key = row.Key.Trim();
                if (key.Length == 0)
                {
                    return $"Every {what} needs a name.";
                }

                if (!seen.Add(key))
                {
                    return $"There are two {what}s named {key}.";
                }

                if (row.Value.Trim().Length == 0)
                {
                    return $"The {what} {key} needs a {(table == Tasks ? "command" : table == Dependencies ? "version" : "connection")}.";
                }
            }
        }

        return Members.Any(m => m.Trim().Length == 0) ? "A member of the solution has no folder." : null;
    }

    /// <summary>The text of the sinew.toml with the form's values written into it.</summary>
    public string Write()
    {
        string text = _original;
        foreach (var field in Fields)
        {
            string value = Values.GetValueOrDefault(field, "").Trim();
            if (value == Current(_original, field))
            {
                continue;
            }

            text = TomlEdit.Set(text, field.Table, field.Key, value.Length == 0 ? null : field.Kind == SettingKind.Switch ? value : TomlEdit.Quote(value));
        }

        foreach (var (table, rows) in Tables)
        {
            var before = TomlEdit.Entries(_original, table);
            var keys = rows.Select(r => r.Key.Trim()).ToHashSet(StringComparer.Ordinal);
            foreach (var gone in before.Where(e => !keys.Contains(e.Key)))
            {
                text = TomlEdit.Set(text, table, gone.Key, null);
            }

            foreach (var row in rows)
            {
                string key = row.Key.Trim(), value = row.Value.Trim();
                var old = before.FirstOrDefault(e => e.Key == key);
                if (old is not null && Shown(old.Raw) == value)
                {
                    continue;
                }

                text = TomlEdit.Set(text, table, key, Raw(value));
            }
        }

        if (IsSolution)
        {
            var members = Members.Select(m => m.Trim()).ToList();
            if (!members.SequenceEqual(SolutionMembers.Read(_original)))
            {
                text = TomlEdit.Set(text, "solution", "members", "[" + string.Join(", ", members.Select(TomlEdit.Quote)) + "]");
            }
        }

        return text;
    }

    /// <summary>A value as the list shows it: a string without quotes, anything else as written.</summary>
    internal static string Shown(string raw) => TomlEdit.Unquote(raw) ?? raw.ReplaceLineEndings(" ");

    /// <summary>A value typed in a list as TOML: an inline table or array as typed, anything else as a string.</summary>
    internal static string Raw(string value) => value.StartsWith('{') || value.StartsWith('[') ? value : TomlEdit.Quote(value);

    private static string Current(string text, SettingField field)
        => field.Kind == SettingKind.Switch
            ? TomlEdit.GetBool(text, field.Table, field.Key) switch { true => "true", false => "false", null => "" }
            : TomlEdit.GetString(text, field.Table, field.Key) ?? "";
}
