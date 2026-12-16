using System.Text.Json.Nodes;

namespace Sinew.Studio.Agents;

/// <summary>
/// The agent command, kept in settings.json in Studio's folder of the user's application data. Claude is the
/// default: the claude-agent-acp adapter from npm, which signs in with the person's own Claude account.
/// </summary>
internal static class AgentSettings
{
    public const string DefaultCommand = "npx -y @agentclientprotocol/claude-agent-acp@latest";

    /// <summary>Overrides the saved command, for tests and for trying another agent once.</summary>
    public const string Variable = "SINEW_STUDIO_AGENT";

    public static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
        "SinewStudio",
        "settings.json");

    /// <summary>Whether the person has set an agent up: a command saved in Settings, or the variable.</summary>
    public static bool IsConfigured
    {
        get
        {
            if (Environment.GetEnvironmentVariable(Variable) is { Length: > 0 })
            {
                return true;
            }

            try
            {
                return File.Exists(SettingsPath) && JsonNode.Parse(File.ReadAllText(SettingsPath))?["agentCommand"] is JsonValue value && value.TryGetValue(out string? saved) && saved.Length > 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
            {
                return false;
            }
        }
    }

    public static string LoadCommand()
    {
        if (Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } configured)
        {
            return configured;
        }

        try
        {
            return File.Exists(SettingsPath) && JsonNode.Parse(File.ReadAllText(SettingsPath))?["agentCommand"]?.GetValue<string>() is { Length: > 0 } saved
                ? saved
                : DefaultCommand;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return DefaultCommand;
        }
    }

    public static void SaveCommand(string command)
    {
        try
        {
            JsonObject settings = File.Exists(SettingsPath) && JsonNode.Parse(File.ReadAllText(SettingsPath)) is JsonObject existing ? existing : [];
            settings["agentCommand"] = command;
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, settings.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // Not being able to remember the command is no reason to stop the agent.
        }
    }
}
