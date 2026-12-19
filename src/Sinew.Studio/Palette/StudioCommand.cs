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

    /// <summary>
    /// Reads a shortcut as settings write it: modifiers and a key joined by +, such as Ctrl+Shift+Enter. Ctrl, Cmd and
    /// Command all mean the command key (Cmd on macOS). Returns null when it is not a shortcut.
    /// </summary>
    public static Shortcut? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string[] parts = text.Trim().Split('+');
        // "Ctrl++" names the plus key.
        if (text.TrimEnd().EndsWith("++", StringComparison.Ordinal))
        {
            parts = [.. text.Trim()[..^2].Split('+'), "+"];
        }

        bool command = false, shift = false, alt = false;
        foreach (string modifier in parts[..^1])
        {
            switch (modifier.Trim().ToLowerInvariant())
            {
                case "ctrl" or "control" or "cmd" or "command" or "meta" or "⌘":
                    command = true;
                    break;
                case "shift" or "⇧":
                    shift = true;
                    break;
                case "alt" or "option" or "opt" or "⌥":
                    alt = true;
                    break;
                default:
                    return null;
            }
        }

        return KeyFor(parts[^1].Trim()) is { } key ? new Shortcut(key, command, shift, alt) : null;
    }

    /// <summary>The shortcut as settings keep it, the same on every computer: Ctrl+Shift+Enter.</summary>
    public string Text => string.Join("+", new[] { Command ? "Ctrl" : null, Shift ? "Shift" : null, Alt ? "Alt" : null, KeyText(Key) }.Where(p => p is not null));

    private static readonly (string Text, Key Key)[] Named =
    [
        ("Enter", Key.Enter), ("Esc", Key.Escape), ("Tab", Key.Tab), ("Space", Key.Space), ("Backspace", Key.Back),
        ("Delete", Key.Delete), ("Insert", Key.Insert), ("Home", Key.Home), ("End", Key.End), ("PageUp", Key.PageUp),
        ("PageDown", Key.PageDown), ("Up", Key.Up), ("Down", Key.Down), ("Left", Key.Left), ("Right", Key.Right),
        (",", Key.OemComma), (".", Key.OemPeriod), ("/", Key.OemQuestion), ("\\", Key.OemPipe), (";", Key.OemSemicolon),
        ("'", Key.OemQuotes), ("[", Key.OemOpenBrackets), ("]", Key.OemCloseBrackets), ("-", Key.OemMinus), ("=", Key.OemPlus),
        ("`", Key.OemTilde), ("+", Key.OemPlus),
    ];

    internal static Key? KeyFor(string text)
    {
        if (text.Length == 1 && char.IsAsciiLetter(text[0]))
        {
            return Enum.Parse<Key>(text.ToUpperInvariant());
        }

        if (text.Length == 1 && char.IsAsciiDigit(text[0]))
        {
            return Key.D0 + (text[0] - '0');
        }

        if (text.Length is 2 or 3 && text[0] is 'F' or 'f' && int.TryParse(text.AsSpan(1), out int f) && f is >= 1 and <= 12)
        {
            return Key.F1 + (f - 1);
        }

        foreach (var (name, key) in Named)
        {
            if (string.Equals(name, text, StringComparison.OrdinalIgnoreCase) || (name == "Esc" && string.Equals(text, "Escape", StringComparison.OrdinalIgnoreCase)))
            {
                return key;
            }
        }

        return null;
    }

    internal static string KeyText(Key key)
    {
        if (key is >= Key.A and <= Key.Z)
        {
            return key.ToString();
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            return ((char)('0' + (key - Key.D0))).ToString();
        }

        if (key is >= Key.F1 and <= Key.F12)
        {
            return "F" + (key - Key.F1 + 1);
        }

        foreach (var (name, named) in Named)
        {
            if (named == key)
            {
                return name;
            }
        }

        return key.ToString();
    }

    public override string ToString()
    {
        string key = Key == Key.Enter && OperatingSystem.IsMacOS() ? "↩" : KeyText(Key);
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
