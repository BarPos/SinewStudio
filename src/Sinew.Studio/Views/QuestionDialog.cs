using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Sinew.Studio.Views;

/// <summary>
/// The window a script's ask, confirm, choose and ask secret open in Studio: what the script said
/// before the question (such as the list of choices), the question, and a box for the answer.
/// </summary>
internal sealed class QuestionDialog : Window
{
    private readonly TextBox _answer;

    public QuestionDialog(string prompt, IReadOnlyList<string> said, bool hidden)
    {
        Title = "The script asks";
        SizeToContent = SizeToContent.WidthAndHeight;
        MinWidth = 380;
        MaxWidth = 640;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        Prompt = prompt.TrimEnd().TrimEnd(':').TrimEnd();
        var panel = new StackPanel { Margin = new Avalonia.Thickness(16), Spacing = 10 };
        if (said.Count > 0)
        {
            panel.Children.Add(new SelectableTextBlock
            {
                Text = string.Join('\n', said),
                FontFamily = new FontFamily("Cascadia Code, Consolas, Menlo, DejaVu Sans Mono, monospace"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        panel.Children.Add(new TextBlock { Text = Prompt, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        _answer = new TextBox { PasswordChar = hidden ? '•' : default, MinWidth = 340 };
        panel.Children.Add(_answer);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        var stop = new Button { Content = "Stop the run", IsCancel = true };
        ok.Click += (_, _) => Close(_answer.Text ?? "");
        stop.Click += (_, _) => Close(null);
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { stop, ok },
        });
        Content = panel;
        Opened += (_, _) => _answer.Focus(NavigationMethod.Tab);
    }

    /// <summary>The question as shown, without the trailing colon.</summary>
    public string Prompt { get; }

    /// <summary>Answers as if typed and OK was pressed; the smoke test uses it.</summary>
    internal void Answer(string text)
    {
        _answer.Text = text;
        Close(text);
    }
}
