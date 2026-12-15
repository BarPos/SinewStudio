using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Sinew.Studio.Session;

namespace Sinew.Studio.Views;

/// <summary>
/// The console: what each run printed and returned, with an input line under it. Enter runs the input;
/// Shift+Enter starts a new line inside it.
/// </summary>
internal sealed class ConsoleView : DockPanel
{
    private static readonly FontFamily Mono = new("Cascadia Code, Consolas, Menlo, DejaVu Sans Mono, monospace");

    private readonly SelectableTextBlock _transcript;
    private readonly ScrollViewer _scroller;
    private readonly TextBox _input;
    private readonly List<string> _history = [];
    private int _historyIndex;

    public ConsoleView()
    {
        _input = new TextBox
        {
            FontFamily = Mono,
            FontSize = 13,
            AcceptsReturn = false,
            PlaceholderText = "Type Sinew code and press Enter",
            Margin = new Avalonia.Thickness(4),
        };
        _input.KeyDown += OnInputKeyDown;
        SetDock(_input, Avalonia.Controls.Dock.Bottom);
        Children.Add(_input);

        _transcript = new SelectableTextBlock
        {
            FontFamily = Mono,
            FontSize = 13,
            TextWrapping = TextWrapping.NoWrap,
            Margin = new Avalonia.Thickness(8, 4),
            VerticalAlignment = VerticalAlignment.Top,
        };
        _scroller = new ScrollViewer
        {
            Content = _transcript,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        Children.Add(_scroller);
    }

    /// <summary>Raised with the code when the user presses Enter in the input line.</summary>
    public event EventHandler<string>? Submitted;

    /// <summary>Everything the console shows, as text.</summary>
    public string Transcript => _transcript.Text ?? "";

    /// <summary>Adds a run to the transcript: the code, what it printed, and its value or error.</summary>
    public void Append(RunOutcome outcome)
    {
        var text = new System.Text.StringBuilder(_transcript.Text);
        foreach (string line in outcome.Code.TrimEnd().Split('\n'))
        {
            text.Append(text.Length == 0 || text[^1] == '\n' ? "" : "\n").Append("> ").Append(line.TrimEnd('\r')).Append('\n');
        }

        if (outcome.Output.Length > 0)
        {
            text.Append(outcome.Output.TrimEnd()).Append('\n');
        }

        if (outcome.Error is not null)
        {
            text.Append(outcome.Error.TrimEnd()).Append('\n');
        }
        else if (outcome.Png is not null)
        {
            text.Append("(chart shown in Plots)\n");
        }
        else if (outcome.Display is not null)
        {
            text.Append(outcome.Display.TrimEnd()).Append('\n');
        }

        _transcript.Text = text.ToString();
        _scroller.ScrollToEnd();
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when !e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                string code = _input.Text ?? "";
                if (code.Trim().Length > 0)
                {
                    _history.Add(code);
                    _historyIndex = _history.Count;
                    _input.Text = "";
                    Submitted?.Invoke(this, code);
                }

                e.Handled = true;
                break;
            case Key.Up when _historyIndex > 0:
                _input.Text = _history[--_historyIndex];
                _input.CaretIndex = _input.Text.Length;
                e.Handled = true;
                break;
            case Key.Down when _historyIndex < _history.Count:
                _historyIndex++;
                _input.Text = _historyIndex < _history.Count ? _history[_historyIndex] : "";
                _input.CaretIndex = _input.Text.Length;
                e.Handled = true;
                break;
        }
    }
}
