using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using TextMateSharp.Grammars;

namespace Sinew.Studio.Editor;

/// <summary>
/// Keeps a code editor in Studio's colours: the TextMate theme that matches the light or dark variant, with the
/// editor's background, current line and selection taken from the Studio theme. Follows theme changes until disposed.
/// </summary>
internal sealed class EditorTheme : IDisposable
{
    private readonly TextEditor _editor;
    private readonly TextMate.Installation _textMate;
    private readonly string _background;
    private ThemeVariant? _applied;

    private EditorTheme(TextEditor editor, TextMate.Installation textMate, string background)
    {
        _editor = editor;
        _textMate = textMate;
        _background = background;
        // Room around the line numbers, and no dotted rule between them and the code.
        foreach (var margin in editor.TextArea.LeftMargins)
        {
            if (margin is AvaloniaEdit.Editing.LineNumberMargin numbers)
            {
                numbers.Margin = new Thickness(8, 0, 10, 0);
            }
            else if (margin is Avalonia.Controls.Shapes.Line rule)
            {
                rule.IsVisible = false;
            }
        }

        Apply();
        if (Application.Current is { } app)
        {
            app.ActualThemeVariantChanged += OnThemeChanged;
        }
    }

    /// <summary>Colours <paramref name="editor"/> now and whenever the theme changes.</summary>
    /// <param name="background">The Studio brush for the editor's background, such as StudioPanelBrush.</param>
    public static EditorTheme Track(TextEditor editor, TextMate.Installation textMate, string background = "StudioPanelBrush")
        => new(editor, textMate, background);

    /// <summary>Whether the app shows its dark variant.</summary>
    public static bool IsDark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    /// <summary>The TextMate theme for the variant on show.</summary>
    public static ThemeName TextMateTheme => IsDark ? ThemeName.DarkPlus : ThemeName.LightPlus;

    private void OnThemeChanged(object? sender, EventArgs e) => Apply();

    private void Apply()
    {
        var variant = Application.Current?.ActualThemeVariant ?? ThemeVariant.Light;
        if (variant != _applied)
        {
            _applied = variant;
            _textMate.SetTheme(new SinewRegistryOptions(TextMateTheme).GetDefaultTheme());
        }

        // TextMate sets the editor's colours from its theme; Studio's own surfaces win.
        if (Resource(_background) is { } background)
        {
            _editor.Background = background;
        }

        if (Resource("StudioCurrentLineBrush") is { } line)
        {
            _editor.TextArea.TextView.CurrentLineBackground = line;
            _editor.TextArea.TextView.CurrentLineBorder = new Pen(Brushes.Transparent);
        }

        if (Resource("StudioSelectionBrush") is { } selection)
        {
            _editor.TextArea.SelectionBrush = selection;
            _editor.TextArea.SelectionBorder = null;
        }

        if (Resource("StudioMutedBrush") is { } muted)
        {
            _editor.LineNumbersForeground = muted;
        }

        _editor.Options.HighlightCurrentLine = true;
    }

    private static IBrush? Resource(string key)
        => Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out object? value) && value is IBrush brush ? brush : null;

    public void Dispose()
    {
        if (Application.Current is { } app)
        {
            app.ActualThemeVariantChanged -= OnThemeChanged;
        }
    }
}
