using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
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

    /// <summary>A right-click menu item; <paramref name="gesture"/> is the shortcut shown beside it.</summary>
    public static MenuItem Item(string header, Action action, KeyGesture? gesture = null, bool enabled = true)
    {
        var item = new MenuItem { Header = header, InputGesture = gesture, IsEnabled = enabled };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>A right-click menu of items; a null entry is a separator (never two in a row, nor at either end).</summary>
    public static ContextMenu Menu(params MenuItem?[] items)
    {
        var menu = new ContextMenu();
        Fill(menu, items);
        return menu;
    }

    /// <summary>Replaces the items of <paramref name="menu"/>, as <see cref="Menu"/> lays them out.</summary>
    public static void Fill(ContextMenu menu, params MenuItem?[] items) => Fill(menu.Items, items);

    /// <summary>Replaces the items of a drop-down <paramref name="menu"/>, as <see cref="Menu"/> lays them out.</summary>
    public static void Fill(MenuFlyout menu, params MenuItem?[] items) => Fill(menu.Items, items);

    /// <summary>Replaces the items of the submenu <paramref name="menu"/>, as <see cref="Menu"/> lays them out.</summary>
    public static void Fill(MenuItem menu, params MenuItem?[] items) => Fill(menu.Items, items);

    private static void Fill(ItemCollection menu, MenuItem?[] items)
    {
        menu.Clear();
        bool separate = false;
        foreach (var item in items)
        {
            if (item is null)
            {
                separate = menu.Count > 0;
                continue;
            }

            if (separate)
            {
                menu.Add(new Separator());
                separate = false;
            }

            menu.Add(item);
        }
    }
}
