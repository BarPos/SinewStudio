using Avalonia.Input;

namespace Sinew.Studio.Palette;

/// <summary>A key combination. Command is Ctrl, or Cmd on macOS (either is accepted everywhere).</summary>
internal sealed record Shortcut(Key Key, bool Command = false, bool Shift = false, bool Alt = false)
{
    public bool Matches(KeyEventArgs e)
    {
        bool command = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        return e.Key == Key && command == Command && e.KeyModifiers.HasFlag(KeyModifiers.Shift) == Shift && e.KeyModifiers.HasFlag(KeyModifiers.Alt) == Alt;
    }

    /// <summary>The gesture for a native menu: Cmd on macOS, Ctrl elsewhere.</summary>
    public KeyGesture Gesture => new(Key,
        (Command ? (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) : KeyModifiers.None)
        | (Shift ? KeyModifiers.Shift : KeyModifiers.None)
        | (Alt ? KeyModifiers.Alt : KeyModifiers.None));

    public override string ToString()
    {
        string key = Key switch
        {
            Key.Enter => OperatingSystem.IsMacOS() ? "↩" : "Enter",
            Key.OemComma => ",",
            Key.Escape => "Esc",
            _ => Key.ToString(),
        };
        if (OperatingSystem.IsMacOS())
        {
            return (Alt ? "⌥" : "") + (Shift ? "⇧" : "") + (Command ? "⌘" : "") + key;
        }

        return string.Join("+", new[] { Command ? "Ctrl" : null, Shift ? "Shift" : null, Alt ? "Alt" : null, key }.Where(p => p is not null));
    }
}

/// <summary>Something Studio can do from the command palette, a shortcut or the menu.</summary>
internal sealed record StudioCommand(string Category, string Title, Shortcut? Shortcut, Func<Task> Run)
{
    /// <summary>What the palette shows and matches: "Category: Title".</summary>
    public string Label => $"{Category}: {Title}";
}
