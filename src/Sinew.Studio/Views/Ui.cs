using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Sinew.Studio.Views;

/// <summary>Small pieces the panes share, styled by the Studio theme.</summary>
internal static class Ui
{
    /// <summary>A centred title and a line of help, for a pane with nothing to show yet.</summary>
    public static StackPanel EmptyState(string title, string text) => new()
    {
        Spacing = 6,
        Margin = new Thickness(16),
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        Children =
        {
            new TextBlock { Text = title, Classes = { "empty-title" } },
            new TextBlock { Text = text, Classes = { "empty-text" } },
        },
    };

    /// <summary>A quiet button with a tooltip.</summary>
    public static Button Flat(string content, string? tip = null)
    {
        var button = new Button { Content = content, Classes = { "flat" } };
        if (tip is not null)
        {
            ToolTip.SetTip(button, tip);
        }

        return button;
    }

    /// <summary>A small bordered button with a tooltip.</summary>
    public static Button Small(string content, string? tip = null)
    {
        var button = new Button { Content = content, Classes = { "small" } };
        if (tip is not null)
        {
            ToolTip.SetTip(button, tip);
        }

        return button;
    }
}
