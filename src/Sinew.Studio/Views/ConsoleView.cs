using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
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
    private const int HistoryKept = 200;
    private readonly List<string> _history = App.Options.SmokeTest ? [] : StudioSettings.LoadList("consoleHistory");
    private int _historyIndex = -1;
    private readonly System.Text.StringBuilder _pending = new();
    private readonly System.Text.StringBuilder _plain = new();
    private readonly WrapPanel _savedFiles = new() { Orientation = Orientation.Horizontal, ItemSpacing = 4 };
    private readonly Border _savedBar;
    private StyledText _styles = new();
    private readonly DispatcherTimer _flushTimer;

    /// <summary>The size of the console's text, which follows the editor's zoom.</summary>
    public double TextSize
    {
        get => _transcript.FontSize;
        set
        {
            _transcript.FontSize = value;
            _transcript.LineHeight = Math.Round(value * 1.45);
            _input.FontSize = value;
        }
    }

    public ConsoleView()
    {
        _flushTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => FlushPending());
        _input = new TextBox
        {
            FontFamily = Mono,
            FontSize = 13,
            AcceptsReturn = false,
            PlaceholderText = "Type Sinew code and press Enter",
            InnerLeftContent = new TextBlock { Text = "›", Classes = { "mono" }, FontSize = 15, Margin = new Avalonia.Thickness(10, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center, Foreground = Avalonia.Application.Current?.FindResource("StudioAccentBrush") as IBrush },
            Margin = new Avalonia.Thickness(8, 4, 8, 8),
        };
        _input.KeyDown += OnInputKeyDown;
        SetDock(_input, Avalonia.Controls.Dock.Bottom);
        Children.Add(_input);

        var close = Ui.Flat("✕", "Hide this line");
        close.Click += (_, _) => ShowSaved([]);
        SetDock(close, Avalonia.Controls.Dock.Right);
        _savedBar = new Border
        {
            IsVisible = false,
            Padding = new Avalonia.Thickness(12, 2, 8, 0),
            Child = new DockPanel { Children = { close, _savedFiles } },
        };
        SetDock(_savedBar, Avalonia.Controls.Dock.Bottom);
        Children.Add(_savedBar);

        _transcript = new SelectableTextBlock
        {
            FontFamily = Mono,
            FontSize = 13,
            TextWrapping = TextWrapping.NoWrap,
            LineHeight = 19,
            Margin = new Avalonia.Thickness(12, 8),
            VerticalAlignment = VerticalAlignment.Top,
        };
        _scroller = new ScrollViewer
        {
            Content = _transcript,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        Children.Add(_scroller);
        var menu = new ContextMenu();
        menu.Opening += (_, _) => Ui.Fill(menu,
            Ui.Item("Copy", () => _transcript.Copy(), enabled: _transcript.SelectionStart != _transcript.SelectionEnd),
            Ui.Item("Copy everything", () => _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(Transcript)),
            Ui.Item("Select all", () => _transcript.SelectAll()),
            null,
            Ui.Item("Clear the console", Clear));
        _transcript.ContextMenu = menu;
    }

    /// <summary>Puts the caret in the input line.</summary>
    public void FocusInput() => _input.Focus();

    /// <summary>Raised with the code when the user presses Enter in the input line.</summary>
    public event EventHandler<string>? Submitted;

    /// <summary>Empties the transcript; the session and its bindings stay.</summary>
    public void Clear()
    {
        FlushPending();
        _transcript.Inlines?.Clear();
        _plain.Clear();
        _styles = new StyledText();
        ShowSaved([]);
    }

    /// <summary>Raised with the full path of a saved file the person wants to see.</summary>
    public event Action<string>? SavedFileOpened;

    /// <summary>The files the last run saved, each offered as a button over the input line.</summary>
    public IReadOnlyList<string> Saved { get; private set; } = [];

    private void ShowSaved(IReadOnlyList<string> files)
    {
        const int Shown = 6;
        Saved = files;
        _savedBar.IsVisible = files.Count > 0;
        _savedFiles.Children.Clear();
        if (files.Count == 0)
        {
            return;
        }

        _savedFiles.Children.Add(new TextBlock { Text = "Saved", Classes = { "muted" }, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        foreach (string file in files.TakeLast(Shown))
        {
            var open = Ui.Small(Path.GetFileName(file), $"Open {file}");
            open.Click += (_, _) => SavedFileOpened?.Invoke(file);
            _savedFiles.Children.Add(open);
        }

        if (files.Count > Shown)
        {
            _savedFiles.Children.Add(new TextBlock { Text = $"and {files.Count - Shown} more", Classes = { "muted" }, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        }
    }

    // Everything the transcript shows goes through here: its text is kept apart, without colours.
    private void Write(string text)
    {
        var pieces = _styles.Read(text);
        foreach (var piece in pieces)
        {
            _plain.Append(piece.Text);
        }

        StyledRuns.Append(_transcript, pieces);
    }

    private void StartLine()
    {
        // A look a cut-off run left on ends with it.
        _styles = new StyledText();
        if (_plain.Length > 0 && _plain[^1] != '\n')
        {
            Write("\n");
        }
    }

    /// <summary>Everything the console shows, as text.</summary>
    public string Transcript => _plain.ToString();

    /// <summary>Adds a finished run to the transcript: the code, what it printed, and its value or error.</summary>
    public void Append(RunOutcome outcome)
    {
        BeginRun(outcome.Code);
        WriteOutput(outcome.StyledOutput);
        EndRun(outcome, outputShown: true);
    }

    /// <summary>Shows the code of a run that is starting; its output follows through <see cref="WriteOutput"/>.</summary>
    public void BeginRun(string code)
    {
        FlushPending();
        ShowSaved([]);
        StartLine();
        foreach (string line in code.TrimEnd().Split('\n'))
        {
            Write("> " + line.TrimEnd('\r') + "\n");
        }

        _scroller.ScrollToEnd();
    }

    /// <summary>Adds printed text to the transcript. Safe to call from any thread: text shows within a tenth of a second.</summary>
    public void WriteOutput(string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        lock (_pending)
        {
            _pending.Append(text);
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            FlushPending();
        }
        else
        {
            Dispatcher.UIThread.Post(() => _flushTimer.Start());
        }
    }

    /// <summary>Ends a run: its error, or its value (a chart is shown in Plots instead).</summary>
    public void EndRun(RunOutcome outcome, bool outputShown = true)
    {
        if (!outputShown)
        {
            WriteOutput(outcome.StyledOutput);
        }

        FlushPending();
        StartLine();
        if (outcome.Error is not null)
        {
            Write(outcome.Error.TrimEnd() + "\n");
        }
        else if (outcome.Png is not null)
        {
            Write(SessionHost.ChartLine + "\n");
        }
        else if (outcome.Html is not null && !outcome.IsPluginValue)
        {
            Write("(report shown in Reports)\n");
        }
        else if (outcome.StyledDisplay is { } display)
        {
            Write(display.TrimEnd() + "\n");
        }

        ShowSaved(outcome.Saved);
        _scroller.ScrollToEnd();
    }

    private void FlushPending()
    {
        _flushTimer.Stop();
        string text;
        lock (_pending)
        {
            text = _pending.ToString();
            _pending.Clear();
        }

        if (text.Length > 0)
        {
            Write(text);
            _scroller.ScrollToEnd();
        }
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when !e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                string code = _input.Text ?? "";
                if (code.Trim().Length > 0)
                {
                    if (_history.Count == 0 || _history[^1] != code)
                    {
                        _history.Add(code);
                        if (_history.Count > HistoryKept)
                        {
                            _history.RemoveRange(0, _history.Count - HistoryKept);
                        }

                        if (!App.Options.SmokeTest)
                        {
                            StudioSettings.SaveList("consoleHistory", _history);
                        }
                    }

                    _historyIndex = _history.Count;
                    _input.Text = "";
                    Submitted?.Invoke(this, code);
                }

                e.Handled = true;
                break;
            case Key.Up when (_historyIndex < 0 ? _historyIndex = _history.Count : _historyIndex) > 0:
                _input.Text = _history[--_historyIndex];
                _input.CaretIndex = _input.Text.Length;
                e.Handled = true;
                break;
            case Key.Down when _historyIndex >= 0 && _historyIndex < _history.Count:
                _historyIndex++;
                _input.Text = _historyIndex < _history.Count ? _history[_historyIndex] : "";
                _input.CaretIndex = _input.Text.Length;
                e.Handled = true;
                break;
        }
    }
}
