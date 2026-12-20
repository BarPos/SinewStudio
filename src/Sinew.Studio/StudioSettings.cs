using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Styling;

namespace Sinew.Studio;

/// <summary>Studio's own settings, kept with the agent command in settings.json.</summary>
internal static class StudioSettings
{
    /// <summary>Overrides the saved theme: system, or the id of one of <see cref="StudioThemes.All"/>.</summary>
    public const string ThemeVariable = "SINEW_STUDIO_THEME";

    public static string? Load(string key)
    {
        try
        {
            string path = Agents.AgentSettings.SettingsPath;
            return File.Exists(path) && JsonNode.Parse(File.ReadAllText(path))?[key] is JsonValue value && value.TryGetValue(out string? text) ? text : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    public static void Save(string key, string value)
    {
        try
        {
            string path = Agents.AgentSettings.SettingsPath;
            JsonObject settings = File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject existing ? existing : [];
            settings[key] = value;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, settings.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // A setting that cannot be saved is used for this run only.
        }
    }

    /// <summary>A list kept in settings.json, such as the recent folders; empty when none was saved.</summary>
    public static List<string> LoadList(string key)
    {
        try
        {
            string path = Agents.AgentSettings.SettingsPath;
            return File.Exists(path) && JsonNode.Parse(File.ReadAllText(path))?[key] is JsonArray array
                ? [.. array.OfType<JsonValue>().Select(v => v.TryGetValue(out string? text) ? text : null).OfType<string>()]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>Saves a list under <paramref name="key"/>.</summary>
    public static void SaveList(string key, IEnumerable<string> values)
    {
        try
        {
            string path = Agents.AgentSettings.SettingsPath;
            JsonObject settings = File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject existing ? existing : [];
            settings[key] = new JsonArray([.. values.Select(v => (JsonNode?)JsonValue.Create(v))]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, settings.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // Kept for this run only.
        }
    }

    /// <summary>The theme to start with: the variable, else the saved choice, else the system's.</summary>
    public static string Theme
        => (Environment.GetEnvironmentVariable(ThemeVariable) is { Length: > 0 } chosen ? chosen : Load("theme"))?.ToLowerInvariant() is { } id && StudioThemes.Find(id) is not null
            ? id
            : "system";

    /// <summary>Saves <paramref name="theme"/> (system, or a theme's id) and shows it at once.</summary>
    public static void ApplyTheme(string theme)
    {
        Save("theme", theme);
        Chosen = theme;
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = Variant(theme);
        }
    }

    /// <summary>The theme on show: what <see cref="Theme"/> gave at start, or what was chosen since.</summary>
    public static string Chosen { get; private set; } = Theme;

    public static ThemeVariant Variant(string theme) => StudioThemes.Find(theme)?.Variant ?? ThemeVariant.Default;
}
