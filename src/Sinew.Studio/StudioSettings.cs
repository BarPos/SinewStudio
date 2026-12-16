using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Styling;

namespace Sinew.Studio;

/// <summary>Studio's own settings, kept with the agent command in settings.json.</summary>
internal static class StudioSettings
{
    /// <summary>Overrides the saved theme: system, light or dark.</summary>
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

    /// <summary>The theme to start with: the variable, else the saved choice, else the system's.</summary>
    public static string Theme
        => (Environment.GetEnvironmentVariable(ThemeVariable) is { Length: > 0 } chosen ? chosen : Load("theme"))?.ToLowerInvariant() switch
        {
            "light" => "light",
            "dark" => "dark",
            _ => "system",
        };

    public static ThemeVariant Variant(string theme) => theme switch
    {
        "light" => ThemeVariant.Light,
        "dark" => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };
}
