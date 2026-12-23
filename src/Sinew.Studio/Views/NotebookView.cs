using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using Sinew.Studio.Editor;
using Sinew.Studio.Lsp;
using Sinew.Studio.Notebooks;
using Sinew.Studio.Session;
using TextMateSharp.Grammars;

namespace Sinew.Studio.Views;

/// <summary>
/// The notebook editor: Markdown text cells and Sinew code cells, one under the other, each code cell with its
/// output under it. Cells run in the console session, so names bound in one cell are there in the next, in the
/// console and in the Environment pane. Shift+Enter runs a code cell and moves to the next one.
/// </summary>
internal sealed class NotebookView : DockPanel
{
    internal static readonly FontFamily Mono = new("Cascadia Code, Consolas, Menlo, DejaVu Sans Mono, monospace");

    private readonly StackPanel _cells = new() { Spacing = 12, Margin = new Thickness(16, 8, 16, 16), MaxWidth = 980 };
    private readonly ScrollViewer _scroller;
    private readonly TextBox _title;
    private bool _loading;

    public NotebookView()
    {
        _title = new TextBox { PlaceholderText = "Title (optional)", MinWidth = 220, VerticalAlignment = VerticalAlignment.Center };
        _title.TextChanged += (_, _) => OnChanged();
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(10, 6) };
        toolbar.Children.Add(Button("Run all", "Run every code cell from the top", (_, _) => RunAllRequested?.Invoke()));
        toolbar.Children.Add(Button("+ Code", "Add a code cell at the end", (_, _) => AddCell(new NotebookCellText(true, ""), focus: true)));
        toolbar.Children.Add(Button("+ Text", "Add a text cell at the end", (_, _) => AddCell(new NotebookCellText(false, ""), focus: true)));
        toolbar.Children.Add(Button("Render", "Run the notebook from the top in a fresh session and save it as an HTML page next to it", (_, _) => RenderRequested?.Invoke()));
        var formats = new MenuFlyout();
        var renderTo = Button("Render to…", "Save the notebook as a PDF, a Word file or Markdown", (_, _) => { });
        renderTo.Click += (_, _) =>
        {
            Ui.Fill(formats,
                Ui.Item("PDF (.pdf)", () => RenderToRequested?.Invoke(".pdf")),
                Ui.Item("Word (.docx)", () => RenderToRequested?.Invoke(".docx")),
                Ui.Item("Markdown (.md)", () => RenderToRequested?.Invoke(".md")));
            formats.ShowAt(renderTo);
        };
        toolbar.Children.Add(renderTo);
        toolbar.Children.Add(_title);
        SetDock(toolbar, Avalonia.Controls.Dock.Top);
        Children.Add(toolbar);

        _scroller = new ScrollViewer { Content = _cells, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Children.Add(_scroller);
    }

    /// <summary>Raised when a code cell asks to run.</summary>
    public event Func<CellView, Task>? RunRequested;

    public event Action? RunAllRequested;

    public event Action? RenderRequested;

    /// <summary>Raised with the extension of another format to save the notebook in, such as .pdf.</summary>
    public event Action<string>? RenderToRequested;

    /// <summary>Raised when the user changes anything, for the unsaved-changes mark.</summary>
    public event Action? Changed;

    public IReadOnlyList<CellView> Cells => _cells.Children.OfType<CellView>().ToList();

    public IEnumerable<CellView> CodeCells => Cells.Where(c => c.IsCode);

    public string? NotebookTitle => string.IsNullOrWhiteSpace(_title.Text) ? null : _title.Text.Trim();

    /// <summary>The notebook as file text.</summary>
    public string Text => NotebookText.Write(NotebookTitle, Cells.Select(c => c.ToCellText()));

    /// <summary>Replaces the cells with the notebook in <paramref name="text"/>.</summary>
    public void Load(string text)
    {
        _loading = true;
        try
        {
            var (title, cells) = NotebookText.Read(text);
            _title.Text = title ?? "";
            DisposeCells();
            foreach (var cell in cells)
            {
                AddCell(cell, focus: false);
            }

            if (cells.Count == 0)
            {
                AddCell(new NotebookCellText(true, ""), focus: false);
            }
        }
        finally
        {
            _loading = false;
        }
    }

    internal CellView AddCell(NotebookCellText cell, bool focus, int? index = null)
    {
        var view = new CellView(this, cell);
        int at = Math.Clamp(index ?? _cells.Children.Count, 0, _cells.Children.Count);
        _cells.Children.Insert(at, view);
        OnChanged();
        if (focus)
        {
            view.FocusEditor();
            view.BringIntoView();
        }

        return view;
    }

    /// <summary>Asks the window to run every code cell, as the Run all button does.</summary>
    internal void RequestRunAll() => RunAllRequested?.Invoke();

    internal void Remove(CellView cell)
    {
        _cells.Children.Remove(cell);
        cell.Dispose();
        OnChanged();
    }

    /// <summary>
    /// Removes every cell and stops its colouring. TextMate colours each code cell on a background thread that must
    /// be stopped before the editor goes away, or it can touch freed native memory when the program exits.
    /// </summary>
    internal void DisposeCells()
    {
        foreach (var cell in Cells)
        {
            cell.Dispose();
        }

        _cells.Children.Clear();
    }

    internal void Move(CellView cell, int by)
    {
        int index = _cells.Children.IndexOf(cell);
        int to = index + by;
        if (index < 0 || to < 0 || to >= _cells.Children.Count)
        {
            return;
        }

        _cells.Children.RemoveAt(index);
        _cells.Children.Insert(to, cell);
        OnChanged();
    }

    internal async Task RunAsync(CellView cell, bool moveNext)
    {
        if (RunRequested is { } run)
        {
            await run(cell);
        }

        if (moveNext)
        {
            var cells = Cells;
            int index = cells.ToList().IndexOf(cell);
            var next = cells.Skip(index + 1).FirstOrDefault();
            if (next is null)
            {
                next = AddCell(new NotebookCellText(true, ""), focus: false);
            }

            next.FocusEditor();
            next.BringIntoView();
        }
    }

    /// <summary>Errors and warnings in the notebook's code cells, as the last check found them.</summary>
    public IReadOnlyList<EditorDiagnostic> Problems => CodeCells.SelectMany(c => c.Problems).ToList();

    /// <summary>The problems with their places in the notebook file (lines and columns from 1).</summary>
    public IReadOnlyList<(int Line, int Column, bool IsError, string Message)> ProblemsInFile()
    {
        var cells = Cells;
        NotebookText.Write(NotebookTitle, cells.Select(c => c.ToCellText()), out var lines);
        var found = new List<(int, int, bool, string)>();
        for (int i = 0; i < cells.Count && i < lines.Count; i++)
        {
            foreach (var (line, column, problem) in cells[i].ProblemLocations())
            {
                found.Add((lines[i].First + line - lines[i].Skipped + 1, column + 1, problem.IsError, problem.Message));
            }
        }

        return found;
    }

    /// <summary>Raised when the problems under the cells change.</summary>
    public event Action? ProblemsChanged;

    /// <summary>
    /// Shows the language server's problems, which are in the notebook file's lines, under the code cells they
    /// belong to.
    /// </summary>
    public void ShowProblems(IReadOnlyList<LspDiagnostic> diagnostics)
    {
        var cells = Cells;
        NotebookText.Write(NotebookTitle, cells.Select(c => c.ToCellText()), out var lines);
        for (int i = 0; i < cells.Count; i++)
        {
            if (!cells[i].IsCode || i >= lines.Count)
            {
                continue;
            }

            var at = lines[i];
            var mine = new List<(int Line, int Character, int EndLine, int EndCharacter, bool IsError, string Message)>();
            foreach (var d in diagnostics)
            {
                int line = at.CellLine(d.Range.Start.Line);
                if (line < 0)
                {
                    continue;
                }

                int endLine = at.CellLine(d.Range.End.Line);
                int endCharacter = d.Range.End.Character;
                if (endLine < 0)
                {
                    endLine = line;
                    endCharacter = int.MaxValue;
                }

                mine.Add((line, d.Range.Start.Character, endLine, endCharacter, d.Severity == LspSeverity.Error, d.Message));
            }

            cells[i].ShowProblems(mine);
        }

        ProblemsChanged?.Invoke();
    }

    internal void OnChanged()
    {
        if (!_loading)
        {
            Changed?.Invoke();
        }
    }

    internal static Button Button(string text, string tip, EventHandler<RoutedEventArgs> click)
    {
        var button = new Button { Content = text, Classes = { "flat" } };
        ToolTip.SetTip(button, tip);
        button.Click += click;
        return button;
    }
}

/// <summary>One cell of the notebook editor, with its output when it is code.</summary>
internal sealed class CellView : Border, IDisposable
{
    private readonly TextMate.Installation? _textMate;
    private readonly EditorTheme? _theme;
    private readonly NotebookView _owner;
    private readonly TextEditor? _code;
    private readonly TextBox? _markdown;
    private readonly TextBox _name;
    private readonly StackPanel _output = new() { Spacing = 4 };
    private readonly TextBlock _counter;
    private readonly DiagnosticRenderer _problems = new();
    private readonly StackPanel _problemList = new() { Spacing = 2, IsVisible = false };

    public CellView(NotebookView owner, NotebookCellText cell)
    {
        _owner = owner;
        IsCode = cell.IsCode;
        Classes.Add("cell");
        Padding = new Thickness(8);

        _counter = new TextBlock { Text = IsCode ? "[ ]" : "Text", FontFamily = NotebookView.Mono, Classes = { "muted" }, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, MinWidth = 40 };
        _name = new TextBox { Text = cell.Name ?? "", PlaceholderText = "name", Width = 110, IsVisible = IsCode, FontSize = 12 };
        _name.TextChanged += (_, _) => _owner.OnChanged();
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        header.Children.Add(_counter);
        if (IsCode)
        {
            header.Children.Add(NotebookView.Button("▶ Run", "Run this cell (Shift+Enter runs it and moves on)", async (_, _) => await _owner.RunAsync(this, moveNext: false)));
        }

        header.Children.Add(_name);
        header.Children.Add(NotebookView.Button("↑", "Move up", (_, _) => _owner.Move(this, -1)));
        header.Children.Add(NotebookView.Button("↓", "Move down", (_, _) => _owner.Move(this, 1)));
        header.Children.Add(NotebookView.Button("+ Code", "Add a code cell below", (_, _) => _owner.AddCell(new NotebookCellText(true, ""), focus: true, Index + 1)));
        header.Children.Add(NotebookView.Button("+ Text", "Add a text cell below", (_, _) => _owner.AddCell(new NotebookCellText(false, ""), focus: true, Index + 1)));
        header.Children.Add(NotebookView.Button("✕", "Delete this cell", (_, _) => _owner.Remove(this)));

        Control body;
        if (IsCode)
        {
            _code = new TextEditor
            {
                Text = cell.Source,
                FontFamily = NotebookView.Mono,
                FontSize = 13,
                ShowLineNumbers = true,
                MinHeight = 24,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Padding = new Thickness(4, 6),
            };
            _code.Options.ConvertTabsToSpaces = true;
            _code.Options.IndentationSize = 2;
            _textMate = _code.InstallTextMate(new SinewRegistryOptions(EditorTheme.TextMateTheme));
            _textMate.SetGrammar(SinewRegistryOptions.ScopeName);
            _theme = EditorTheme.Track(_code, _textMate, "StudioRaisedBrush");
            _code.Document.TextChanged += (_, _) => _owner.OnChanged();
            _code.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            _code.TextArea.TextView.BackgroundRenderers.Add(_problems);
            _code.TextArea.TextView.PointerHover += OnPointerHover;
            _code.TextArea.TextView.PointerHoverStopped += (_, _) => ToolTip.SetIsOpen(_code, false);
            body = _code;
        }
        else
        {
            _markdown = new TextBox
            {
                Text = cell.Source,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                PlaceholderText = "Markdown text: # headings, **bold**, lists, links",
                BorderThickness = new Thickness(0),
            };
            _markdown.TextChanged += (_, _) => _owner.OnChanged();
            body = _markdown;
        }

        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(header);
        panel.Children.Add(body);
        panel.Children.Add(_problemList);
        panel.Children.Add(_output);
        Child = panel;

        // A right click on the cell offers what its buttons do, and more; in the code it adds the clipboard.
        var menu = new ContextMenu();
        menu.Opening += (_, _) => Ui.Fill(menu, MenuItems(clipboard: false));
        header.ContextMenu = menu;
        if (_code is { } code)
        {
            var codeMenu = new ContextMenu();
            codeMenu.Opening += (_, _) => Ui.Fill(codeMenu, MenuItems(clipboard: true));
            code.TextArea.ContextMenu = codeMenu;
        }
    }

    /// <summary>The cell's right-click menu: run, the clipboard (in code), add, move and delete.</summary>
    internal MenuItem?[] MenuItems(bool clipboard)
    {
        var key = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        bool selected = _code is { SelectionLength: > 0 };
        return
        [
            IsCode ? Ui.Item("Run cell", () => _ = _owner.RunAsync(this, moveNext: false), new KeyGesture(Key.Enter, KeyModifiers.Shift)) : null,
            Ui.Item("Run all cells", () => _owner.RequestRunAll()),
            null,
            clipboard && _code is { } cut ? Ui.Item("Cut", cut.Cut, new KeyGesture(Key.X, key), selected) : null,
            clipboard && _code is { } copy ? Ui.Item("Copy", copy.Copy, new KeyGesture(Key.C, key), selected) : null,
            clipboard && _code is { } paste ? Ui.Item("Paste", paste.Paste, new KeyGesture(Key.V, key)) : null,
            null,
            Ui.Item("Add a code cell above", () => _owner.AddCell(new NotebookCellText(true, ""), focus: true, Index)),
            Ui.Item("Add a code cell below", () => _owner.AddCell(new NotebookCellText(true, ""), focus: true, Index + 1)),
            Ui.Item("Add a text cell below", () => _owner.AddCell(new NotebookCellText(false, ""), focus: true, Index + 1)),
            null,
            Ui.Item("Move up", () => _owner.Move(this, -1), enabled: Index > 0),
            Ui.Item("Move down", () => _owner.Move(this, 1), enabled: Index < _owner.Cells.Count - 1),
            null,
            Ui.Item("Delete cell", () => _owner.Remove(this)),
        ];
    }

    public bool IsCode { get; }

    public void Dispose()
    {
        _theme?.Dispose();
        _textMate?.Dispose();
    }

    public string Source => _code?.Text ?? _markdown?.Text ?? "";

    /// <summary>The cell's position in the notebook.</summary>
    public int Index => _owner.Cells.ToList().IndexOf(this);

    /// <summary>Sets the code, for the smoke test.</summary>
    internal void SetSource(string text)
    {
        if (_code is not null)
        {
            _code.Text = text;
        }
        else if (_markdown is not null)
        {
            _markdown.Text = text;
        }
    }

    /// <summary>The errors and warnings in this cell's code.</summary>
    public IReadOnlyList<EditorDiagnostic> Problems => _problems.Diagnostics;

    /// <summary>Each problem with its line and column in the cell, from 0.</summary>
    internal IEnumerable<(int Line, int Column, EditorDiagnostic Problem)> ProblemLocations()
    {
        if (_code is null)
        {
            yield break;
        }

        foreach (var problem in _problems.Diagnostics)
        {
            var location = _code.Document.GetLocation(Math.Min(problem.Start, _code.Document.TextLength));
            yield return (location.Line - 1, location.Column - 1, problem);
        }
    }

    /// <summary>Underlines the problems in the cell's code (lines and columns from 0) and lists them under it.</summary>
    internal void ShowProblems(IReadOnlyList<(int Line, int Character, int EndLine, int EndCharacter, bool IsError, string Message)> problems)
    {
        if (_code is null)
        {
            return;
        }

        var document = _code.Document;
        int OffsetOf(int line, int character)
        {
            var docLine = document.GetLineByNumber(Math.Clamp(line + 1, 1, document.LineCount));
            return docLine.Offset + Math.Clamp(character, 0, docLine.Length);
        }

        _problems.Diagnostics = problems
            .Select(p =>
            {
                int start = OffsetOf(p.Line, p.Character);
                int end = OffsetOf(p.EndLine, p.EndCharacter);
                return new EditorDiagnostic(start, Math.Max(end - start, 1), p.IsError, p.Message);
            })
            .ToList();
        _code.TextArea.TextView.InvalidateLayer(_problems.Layer);
        _problemList.Children.Clear();
        foreach (var p in problems)
        {
            _problemList.Children.Add(OutputText($"{(p.IsError ? "error" : "warning")}, line {p.Line + 1}: {p.Message}", p.IsError ? "error-text" : "muted"));
        }

        _problemList.IsVisible = problems.Count > 0;
    }

    private void OnPointerHover(object? sender, PointerEventArgs e)
    {
        if (_code is null)
        {
            return;
        }

        var view = _code.TextArea.TextView;
        var position = view.GetPositionFloor(e.GetPosition(view) + view.ScrollOffset);
        if (position is null)
        {
            return;
        }

        int offset = _code.Document.GetOffset(position.Value.Location);
        if (_problems.At(offset) is { } problem)
        {
            ToolTip.SetTip(_code, problem.Message);
            ToolTip.SetIsOpen(_code, true);
        }
    }

    /// <summary>The last outcome shown under the cell, or null.</summary>
    public RunOutcome? Outcome { get; private set; }

    public NotebookCellText ToCellText() => new(IsCode, Source, string.IsNullOrWhiteSpace(_name.Text) ? null : _name.Text.Trim());

    public void FocusEditor()
    {
        if (_code is not null)
        {
            _code.Focus();
        }
        else
        {
            _markdown?.Focus();
        }
    }

    /// <summary>Marks the cell as running.</summary>
    public void BeginRun()
    {
        _counter.Text = "[*]";
        _output.Children.Clear();
    }

    /// <summary>Shows what the cell's run printed, its value (text, or a picture for charts) or its error.</summary>
    public void ShowOutcome(RunOutcome outcome, int count)
    {
        Outcome = outcome;
        _counter.Text = $"[{count}]";
        _output.Children.Clear();
        if (outcome.StyledOutput.Length > 0)
        {
            // Charts that show drew sit where their line is in the printed text.
            string[] parts = outcome.StyledOutput.TrimEnd('\n').Split(SessionHost.ChartLine);
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim('\n');
                if (part.Length > 0)
                {
                    _output.Children.Add(OutputText(part, null));
                }

                if (i < parts.Length - 1 && i < outcome.Pictures.Count)
                {
                    _output.Children.Add(Picture(outcome.Pictures[i]));
                }
            }
        }

        if (outcome.Error is { } error)
        {
            _output.Children.Add(OutputText(error.TrimEnd('\n'), "error-text"));
        }
        else if (outcome.Png is { } png)
        {
            _output.Children.Add(Picture(png));
        }
        else if (outcome.Html is not null && !outcome.IsPluginValue)
        {
            _output.Children.Add(OutputText("(report shown in Reports)", "muted"));
        }
        else if (outcome.StyledDisplay is { } display)
        {
            _output.Children.Add(OutputText(display.TrimEnd('\n'), null));
        }
    }

    private static Image Picture(byte[] png)
    {
        using var stream = new MemoryStream(png);
        return new Image { Source = new Bitmap(stream), Stretch = Stretch.Uniform, MaxHeight = 420, HorizontalAlignment = HorizontalAlignment.Left };
    }

    private static SelectableTextBlock OutputText(string text, string? style)
    {
        var block = new SelectableTextBlock
        {
            FontFamily = NotebookView.Mono,
            FontSize = 12.5,
            TextWrapping = TextWrapping.NoWrap,
        };
        if (style is not null)
        {
            block.Classes.Add(style);
        }

        StyledRuns.Append(block, StyledText.Parse(text));

        return block;
    }

    private async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        bool command = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (e.Key == Key.Enter && (e.KeyModifiers == KeyModifiers.Shift || command))
        {
            e.Handled = true;
            await _owner.RunAsync(this, moveNext: e.KeyModifiers == KeyModifiers.Shift);
        }
    }
}
