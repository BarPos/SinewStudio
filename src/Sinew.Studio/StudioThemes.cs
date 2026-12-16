using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using TextMateSharp.Grammars;

namespace Sinew.Studio;

/// <summary>One of Studio's colour themes: its colours, the Fluent variant it builds on and the editor's token colours.</summary>
internal sealed record StudioTheme(string Id, string Label, bool IsDark, ThemeName Editor, IReadOnlyDictionary<string, string>? Colors)
{
    /// <summary>The theme variant Avalonia uses for it. Light and Dark are Fluent's own; the others build on one of them.</summary>
    public ThemeVariant Variant => Id switch
    {
        "light" => ThemeVariant.Light,
        "dark" => ThemeVariant.Dark,
        _ => new ThemeVariant(Id, IsDark ? ThemeVariant.Dark : ThemeVariant.Light),
    };
}

/// <summary>
/// The themes Studio offers. Light and Dark live in App.axaml; the others are made here from their colours and added
/// to the app's theme dictionaries at start, so every DynamicResource follows whichever is chosen.
/// </summary>
internal static class StudioThemes
{
    // Keys, in order: workbench, panel, raised, hover, border, text, muted, accent, accent hover, accent soft,
    // error, warning, warning soft, success, current line, selection, text on accent.
    private static readonly string[] Keys =
    [
        "Workbench", "Panel", "Raised", "Hover", "Border", "Text", "Muted", "Accent", "AccentHover", "AccentSoft",
        "Error", "Warning", "WarningSoft", "Success", "CurrentLine", "Selection", "OnAccent",
    ];

    public static readonly IReadOnlyList<StudioTheme> All =
    [
        new("light", "Light", false, ThemeName.LightPlus, null),
        new("paper", "Paper", false, ThemeName.SolarizedLight, Palette(
            "#EFE9DC", "#FBF7EF", "#F3EDE1", "#E6DFD0", "#DDD5C4", "#33302A", "#7A7263", "#B5651D", "#9C5518", "#F4E4D2",
            "#B42318", "#8A6100", "#FBF0D0", "#3F7D20", "#F5EFE3", "#EADBC4", "#FFFFFF")),
        new("dark", "Dark", true, ThemeName.DarkPlus, null),
        new("midnight", "Midnight", true, ThemeName.TomorrowNightBlue, Palette(
            "#0E1424", "#131B2E", "#1A2440", "#22304F", "#24304A", "#D6E2F5", "#7F8FAD", "#5AA9FF", "#7BBBFF", "#1A2F52",
            "#FF7A85", "#F2C14E", "#2E2A1A", "#5BD49A", "#17213A", "#23406E", "#06101F")),
        new("plum", "Plum", true, ThemeName.Dracula, Palette(
            "#1B1622", "#221B2B", "#2B2236", "#362B44", "#382D46", "#ECE4F5", "#9D8FB0", "#C792EA", "#D5A8F0", "#3A2A4D",
            "#FF6E8A", "#F1C76A", "#3A301E", "#7EE0A0", "#281F33", "#4A3563", "#1B1622")),
        new("ember", "Ember", true, ThemeName.DimmedMonokai, Palette(
            "#1A1715", "#211D1A", "#2A2521", "#352E29", "#3A322B", "#EDE3D6", "#A39380", "#F08A4B", "#F5A06A", "#3E2A1C",
            "#FF6B5B", "#E9C46A", "#3A301C", "#9CCC65", "#26211D", "#5A3A22", "#1A1715")),
        new("contrast", "High contrast", true, ThemeName.HighContrastDark, Palette(
            "#000000", "#000000", "#0A0A0A", "#1F1F1F", "#8A8A8A", "#FFFFFF", "#D0D0D0", "#FFD400", "#FFE14D", "#3A3000",
            "#FF5C5C", "#FFD400", "#2A2400", "#3FF23F", "#141414", "#264F78", "#000000")),
    ];

    /// <summary>The theme with <paramref name="id"/>, or null for "system" and unknown ids.</summary>
    public static StudioTheme? Find(string id) => All.FirstOrDefault(t => t.Id == id);

    /// <summary>The theme on show, worked out from the app's actual variant.</summary>
    public static StudioTheme Current
    {
        get
        {
            var variant = Application.Current?.ActualThemeVariant ?? ThemeVariant.Light;
            return All.FirstOrDefault(t => Equals(t.Variant.Key, variant.Key))
                ?? (IsDarkVariant(variant) ? Find("dark")! : Find("light")!);
        }
    }

    private static bool IsDarkVariant(ThemeVariant variant)
    {
        for (ThemeVariant? v = variant; v is not null; v = v.InheritVariant)
        {
            if (v == ThemeVariant.Dark)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Adds the themes made in code to the app's theme dictionaries.</summary>
    public static void Register(Application app)
    {
        foreach (var theme in All)
        {
            if (theme.Colors is null)
            {
                continue;
            }

            var dictionary = new ResourceDictionary();
            foreach (var (key, value) in theme.Colors)
            {
                dictionary[$"Studio{key}Color"] = Color.Parse(value);
            }

            app.Resources.ThemeDictionaries[theme.Variant] = dictionary;
        }
    }

    private static Dictionary<string, string> Palette(params string[] colors)
        => Keys.Zip(colors).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.Ordinal);
}
