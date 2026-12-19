using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;

namespace Sinew.Studio.Views;

/// <summary>A tab next to the editor with a whole value as the console prints it: a list, a record, a long text.</summary>
internal sealed class ValueView : DockPanel
{
    private readonly TextBlock _title;
    private readonly SelectableTextBlock _text;

    public ValueView()
    {
        _title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold, Margin = new Avalonia.Thickness(4, 0) };
        var copy = Ui.Flat("Copy", "Copy the value as text");
        copy.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(Text);
            }
        };
        var bar = new Border
        {
            Classes = { "pane-bar" },
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _title, copy } },
        };
        SetDock(bar, Avalonia.Controls.Dock.Top);
        Children.Add(bar);
        _text = new SelectableTextBlock
        {
            FontFamily = new FontFamily("Cascadia Code, Consolas, Menlo, DejaVu Sans Mono, monospace"),
            FontSize = 12.5,
            Margin = new Avalonia.Thickness(12),
        };
        Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = _text,
        });
    }

    /// <summary>The value's text on show.</summary>
    public string Text { get; private set; } = "";

    public void Show(string name, string type, string text)
    {
        _title.Text = $"{name}  ·  {type}";
        Text = text;
        _text.Text = text;
    }
}
