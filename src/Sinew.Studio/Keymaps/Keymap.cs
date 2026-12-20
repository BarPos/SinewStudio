using System.Text.Json;
using System.Text.Json.Nodes;
using Sinew.Studio.Palette;

namespace Sinew.Studio.Keymaps;

/// <summary>
/// Which keys run which commands: a preset (Studio's own, RStudio's or VS Code's), then the person's own keys on top.
/// Commands are named by their palette label ("Run: Run file"). Settings keeps the preset as "keymap" and the own
/// keys as "keys", a JSON object from label to shortcut ("" for none).
/// </summary>
internal static class Keymap
{
    public const string Studio = "Studio";
    public const string RStudio = "RStudio";
    public const string VsCode = "VS Code";

    public static IReadOnlyList<string> Presets { get; } = [Studio, RStudio, VsCode];

    /// <summary>What each preset changes from Studio's own keys; a null shortcut takes the key away.</summary>
    internal static readonly Dictionary<string, Dictionary<string, string?>> Changes = new(StringComparer.Ordinal)
    {
        [Studio] = [],
        [RStudio] = new(StringComparer.Ordinal)
        {
            ["Run: Run line or selection"] = "Ctrl+Enter",
            ["Run: Run file"] = "Ctrl+Shift+Enter",
            ["Edit: Format the file"] = "Ctrl+Shift+A",
            ["Edit: Comment or uncomment lines"] = "Ctrl+Shift+C",
            ["Edit: Insert a pipe ( | )"] = "Ctrl+Shift+M",
            ["Console: Clear the console"] = "Ctrl+L",
            ["View: Focus the editor"] = "Ctrl+1",
            ["View: Focus the console"] = "Ctrl+2",
            ["View: Show Environment"] = "Ctrl+Shift+8",
            ["View: Show Files"] = "Ctrl+Shift+5",
            ["View: Show Plots"] = "Ctrl+Shift+6",
            ["Go: Go to file…"] = "Ctrl+.",
            ["Run: Run all tests"] = "Ctrl+Shift+T",
            ["Run: Run the project"] = "Ctrl+Shift+B",
            ["Edit: Rename the name…"] = "Ctrl+Alt+Shift+M",
        },
        [VsCode] = new(StringComparer.Ordinal)
        {
            ["Run: Run line or selection"] = "Ctrl+Enter",
            ["Run: Run file"] = "Ctrl+F5",
            ["Edit: Comment or uncomment lines"] = "Ctrl+/",
            ["Console: Clear the console"] = "Ctrl+K",
            ["View: Focus the console"] = "Ctrl+`",
            ["View: Show Files"] = "Ctrl+Shift+E",
            ["View: Show Tests"] = "Ctrl+Shift+T",
            ["Run: Run the project"] = "Ctrl+Shift+B",
        },
    };

    /// <summary>The preset in settings, or Studio's own.</summary>
    public static string LoadPreset() => StudioSettings.Load("keymap") is { } preset && Changes.ContainsKey(preset) ? preset : Studio;

    /// <summary>The person's own keys from settings, by command label; an empty string means no key.</summary>
    public static Dictionary<string, string> LoadOwn()
    {
        var own = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (StudioSettings.Load("keys") is { Length: > 0 } text && JsonNode.Parse(text) is JsonObject keys)
            {
                foreach (var (label, value) in keys)
                {
                    if (value is JsonValue v && v.TryGetValue(out string? shortcut))
                    {
                        own[label] = shortcut;
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Unreadable keys are left out; the preset stays.
        }

        return own;
    }

    public static void SavePreset(string preset) => StudioSettings.Save("keymap", preset);

    public static void SaveOwn(IReadOnlyDictionary<string, string> own)
    {
        var keys = new JsonObject();
        foreach (var (label, shortcut) in own.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            keys[label] = shortcut;
        }

        StudioSettings.Save("keys", keys.ToJsonString());
    }

    /// <summary>
    /// The commands with their keys from <paramref name="preset"/> and then <paramref name="own"/>. A key given to one
    /// command is taken from any other command that had it, so one key never runs two commands.
    /// </summary>
    public static List<StudioCommand> Apply(IReadOnlyList<StudioCommand> commands, string preset, IReadOnlyDictionary<string, string> own)
    {
        var changes = Changes.GetValueOrDefault(preset) ?? [];
        var result = commands.ToList();
        void Give(int index, Shortcut? shortcut)
        {
            if (shortcut is not null)
            {
                for (int i = 0; i < result.Count; i++)
                {
                    if (i != index && result[i].Shortcut == shortcut)
                    {
                        result[i] = result[i] with { Shortcut = null };
                    }
                }
            }

            result[index] = result[index] with { Shortcut = shortcut };
        }

        // The preset first, then the person's own keys, so theirs win any clash.
        foreach (var layer in new IReadOnlyDictionary<string, string?>[] { changes, own.ToDictionary(p => p.Key, p => (string?)p.Value, StringComparer.Ordinal) })
        {
            for (int i = 0; i < result.Count; i++)
            {
                if (layer.TryGetValue(result[i].Label, out string? text))
                {
                    Give(i, string.IsNullOrWhiteSpace(text) ? null : Shortcut.Parse(text));
                }
            }
        }

        return result;
    }

    /// <summary>The commands that share a key, which only happens when settings were edited by hand.</summary>
    public static IEnumerable<IGrouping<Shortcut, StudioCommand>> Clashes(IEnumerable<StudioCommand> commands)
        => commands.Where(c => c.Shortcut is not null).GroupBy(c => c.Shortcut!).Where(g => g.Count() > 1);
}
