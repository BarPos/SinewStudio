using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Sinew.Studio.Views;

/// <summary>Small modal windows: a question with buttons, and a question with a text answer.</summary>
internal static class Dialogs
{
    /// <summary>
    /// Asks <paramref name="text"/> with one button per choice, the first one the default (Enter), and
    /// returns the chosen label; null when the window is closed or Esc is pressed.
    /// </summary>
    public static Task<string?> ChooseAsync(Window owner, string title, string text, params string[] choices)
    {
        var window = MakeWindow(title);
        var panel = new StackPanel { Margin = new Thickness(16), Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        for (int i = choices.Length - 1; i >= 0; i--)
        {
            string choice = choices[i];
            var button = new Button { Content = choice, IsDefault = i == 0, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
            button.Click += (_, _) => window.Close(choice);
            buttons.Children.Add(button);
        }

        panel.Children.Add(buttons);
        window.Content = panel;
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                window.Close(null);
                e.Handled = true;
            }
        };
        Pending = window;
        return window.ShowDialog<string?>(owner);
    }

    /// <summary>
    /// Asks for a line of text, starting from <paramref name="initial"/>; null when cancelled. With
    /// <paramref name="hidden"/> the text shows as dots, for a password or other secret.
    /// </summary>
    public static Task<string?> AskTextAsync(Window owner, string title, string prompt, string initial, string okLabel = "OK", bool hidden = false)
    {
        var window = MakeWindow(title);
        var answer = new TextBox { Text = initial, MinWidth = 340 };
        if (hidden)
        {
            answer.PasswordChar = '\u2022';
        }

        var ok = new Button { Content = okLabel, IsDefault = true, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        ok.Click += (_, _) => window.Close(answer.Text ?? "");
        cancel.Click += (_, _) => window.Close(null);
        window.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 },
                answer,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, ok } },
            },
        };
        window.Opened += (_, _) =>
        {
            answer.Focus(NavigationMethod.Tab);
            answer.SelectAll();
        };
        Pending = window;
        return window.ShowDialog<string?>(owner);
    }

    /// <summary>The dialog shown last, while it is open; the smoke test answers it.</summary>
    internal static Window? Pending { get; private set; }

    private static Window MakeWindow(string title)
    {
        var window = new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            MinWidth = 360,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        window.Closed += (_, _) =>
        {
            if (Pending == window)
            {
                Pending = null;
            }
        };
        return window;
    }
}
