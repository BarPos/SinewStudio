using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using Dock.Model.Avalonia;
using Dock.Model.Avalonia.Controls;
using Dock.Model.Core;
using Sinew.Studio.Editor;
using Sinew.Studio.Notebooks;
using Sinew.Studio.Session;
using Sinew.Studio.Views;
using TextMateSharp.Grammars;
using DockOrientation = Dock.Model.Core.Orientation;

namespace Sinew.Studio;

/// <summary>
/// The Studio window: RStudio's four panes (editor, console, environment, plots) and a project
/// sidebar, as movable Dock panes.
/// </summary>
public sealed partial class MainWindow : Window, Agents.IAgentHost, Agents.IStudioTools
{
    internal const string SampleCode =
        """
        # Ctrl+Enter runs the line the caret is on, or the selection, in the console.
        # Ctrl+Shift+Enter runs the whole file.
        price = 12.50
        count = 3
        total = price * count
        total
        0.1 + 0.2 == 0.3
        """;

    private readonly SessionHost _session;
    private readonly TextEditor _editor;
    private readonly TextMate.Installation _textMate;
    private readonly ConsoleView _console;
    private readonly PlotsView _plots;
    private readonly ReportsView _reports;
    private readonly EnvironmentView _environment;
    private readonly Factory _factory;
    private readonly DocumentDock _documents;
    private readonly Dictionary<string, (Document Document, DataView View)> _dataViews = new(StringComparer.Ordinal);
    private readonly Tool _plotsTool;
    private readonly Tool _reportsTool;
    private readonly ToolDock _outputDock;
    private readonly Document _editorDocument;
    private readonly LanguageFeatures _language;
    private readonly NotebookView _notebook;
    private readonly AgentView _agent;
    private int _cellRuns;
    private string? _file;
    private bool _dirty;
    private string _status = "Ready";
    private CancellationTokenSource? _runCancel;

    // The parameterless constructor is for the Avalonia previewer.
    public MainWindow()
        : this(new StartOptions())
    {
    }

    internal MainWindow(StartOptions options)
    {
        InitializeComponent();

        string? file = options.File is null ? null : Path.GetFullPath(options.File);
        _file = file;
        // Questions from scripts (ask, confirm, choose) open a dialog over this window.
        var questions = new DialogUserInput(() => this, text => _console!.WriteOutput(text), () => Dispatcher.UIThread.Post(() => CancelRun()));
        _session = new SessionHost(file is null ? null : Path.GetDirectoryName(file), questions);

        _editor = new TextEditor
        {
            ShowLineNumbers = true,
            FontFamily = new FontFamily("Cascadia Code, Consolas, Menlo, DejaVu Sans Mono, monospace"),
            FontSize = 13,
            Text = file is not null && File.Exists(file) ? File.ReadAllText(file) : SampleCode,
        };
        _editor.Options.ConvertTabsToSpaces = true;
        _editor.Options.IndentationSize = 2;
        _textMate = _editor.InstallTextMate(new SinewRegistryOptions(ThemeName.LightPlus));
        _textMate.SetGrammar(SinewRegistryOptions.ScopeName);
        _editor.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        _editor.Document.TextChanged += (_, _) => MarkDirty();
        _notebook = new NotebookView();
        _notebook.Changed += MarkDirty;
        _notebook.RunRequested += RunCellAsync;
        _notebook.RunAllRequested += async () => await RunAllCellsAsync();
        _notebook.RenderRequested += async () => await RenderNotebookAsync();
        _language = new LanguageFeatures(_editor, DocumentUri(NotebookText.IsNotebook(file) ? null : file));
        _language.DiagnosticsChanged += () => SetStatus(_status);

        _console = new ConsoleView();
        _console.Submitted += async (_, code) => await RunAsync(code);
        _session.OutputWritten += _console.WriteOutput;
        _plots = new PlotsView();
        _reports = new ReportsView();
        _environment = new EnvironmentView();
        _environment.ViewRequested += async name => await ViewTableAsync(name);
        _environment.ExplainRequested += async name => await RunAsync($"explain {name}");
        _agent = new AgentView
        {
            Host = this,
            Tools = this,
            Folder = () => _file is null ? _session.BaseDirectory : Path.GetDirectoryName(_file)!,
            OpenFile = () => _file,
        };

        var factory = _factory = new Factory();
        var editorDocument = _editorDocument = new Document
        {
            Id = "Editor",
            Title = file is null ? "untitled.snw" : Path.GetFileName(file),
            Content = _editor,
            CanClose = false,
        };
        var documents = _documents = new DocumentDock
        {
            Id = "Documents",
            Proportion = 0.62,
            CanCreateDocument = false,
            VisibleDockables = factory.CreateList<IDockable>(editorDocument),
            ActiveDockable = editorDocument,
        };

        var consoleTool = new Tool { Id = "Console", Title = "Console", Content = _console, CanClose = false };
        var consoleDock = new ToolDock
        {
            Id = "ConsoleDock",
            Alignment = Alignment.Bottom,
            Proportion = 0.38,
            VisibleDockables = factory.CreateList<IDockable>(consoleTool),
            ActiveDockable = consoleTool,
        };

        var center = new ProportionalDock
        {
            Id = "Center",
            Orientation = DockOrientation.Vertical,
            Proportion = 0.52,
            VisibleDockables = factory.CreateList<IDockable>(documents, new ProportionalDockSplitter(), consoleDock),
        };

        var projectTool = new Tool
        {
            Id = "Project",
            Title = "Project",
            Content = Placeholder("Projects, tests and packages come in a later phase.\nFor now Studio opens one .snw file:\nsinew-studio report.snw"),
        };
        var projectDock = new ToolDock
        {
            Id = "ProjectDock",
            Alignment = Alignment.Left,
            Proportion = 0.16,
            VisibleDockables = factory.CreateList<IDockable>(projectTool),
            ActiveDockable = projectTool,
        };

        var environmentTool = new Tool { Id = "Environment", Title = "Environment", Content = _environment, CanClose = false };
        var agentTool = new Tool { Id = "Agent", Title = "Agent", Content = _agent, CanClose = false };
        var environmentDock = new ToolDock
        {
            Id = "EnvironmentDock",
            Alignment = Alignment.Right,
            Proportion = 0.4,
            VisibleDockables = factory.CreateList<IDockable>(environmentTool, agentTool),
            ActiveDockable = environmentTool,
        };

        _plotsTool = new Tool { Id = "Plots", Title = "Plots", Content = _plots, CanClose = false };
        _reportsTool = new Tool { Id = "Reports", Title = "Reports", Content = _reports, CanClose = false };
        _outputDock = new ToolDock
        {
            Id = "OutputDock",
            Alignment = Alignment.Right,
            Proportion = 0.6,
            VisibleDockables = factory.CreateList<IDockable>(_plotsTool, _reportsTool),
            ActiveDockable = _plotsTool,
        };

        var right = new ProportionalDock
        {
            Id = "Right",
            Orientation = DockOrientation.Vertical,
            Proportion = 0.32,
            VisibleDockables = factory.CreateList<IDockable>(environmentDock, new ProportionalDockSplitter(), _outputDock),
        };

        var main = new ProportionalDock
        {
            Id = "Main",
            Orientation = DockOrientation.Horizontal,
            VisibleDockables = factory.CreateList<IDockable>(
                projectDock, new ProportionalDockSplitter(), center, new ProportionalDockSplitter(), right),
        };

        var root = new RootDock
        {
            Id = "Root",
            VisibleDockables = factory.CreateList<IDockable>(main),
            DefaultDockable = main,
            ActiveDockable = main,
        };

        if (NotebookText.IsNotebook(file))
        {
            ShowNotebook(_editor.Text);
            _editor.Text = "";
            _dirty = false;
        }

        factory.InitLayout(root);
        DockHost.Factory = factory;
        DockHost.Layout = root;
        Layout = root;

        RunLineButton.Click += async (_, _) => await RunLineAsync();
        RunFileButton.Click += async (_, _) =>
        {
            if (IsNotebookOpen)
            {
                await RunAllCellsAsync();
            }
            else
            {
                await RunAsync(_editor.Text);
            }
        };
        OpenButton.Click += async (_, _) => await OpenAsync();
        SaveButton.Click += async (_, _) => await SaveAsync(saveAs: false);
        FormatButton.Click += async (_, _) => await FormatAsync();
        StopButton.Click += (_, _) => CancelRun();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        SetStatus("Ready");
        UpdateTitle();
        Opened += async (_, _) => await StartLanguageServerAsync();
        Closed += async (_, _) =>
        {
            _textMate.Dispose();
            _notebook.DisposeCells();
            _session.Dispose();
            await _language.DisposeAsync();
            await _agent.DisconnectAsync();
        };
    }

    /// <summary>Finishes when the language server has started, or has failed to start.</summary>
    internal Task LanguageServerStarted { get; private set; } = Task.CompletedTask;

    internal LanguageFeatures Language => _language;

    private Task StartLanguageServerAsync()
    {
        string root = _file is null ? Environment.CurrentDirectory : Path.GetDirectoryName(_file)!;
        LanguageServerStarted = StartAndReport();
        return LanguageServerStarted;

        async Task StartAndReport()
        {
            await _language.StartAsync(root);
            SetStatus(_status);
        }
    }

    private static string DocumentUri(string? file)
        => file is null ? "untitled:untitled.snw" : new Uri(file).AbsoluteUri;

    private void UpdateTitle()
    {
        string name = _file is null ? (IsNotebookOpen ? "untitled.snwnb" : "untitled.snw") : Path.GetFileName(_file);
        _editorDocument.Title = _dirty ? name + " •" : name;
        Title = $"{name}{(_dirty ? " •" : "")} - Sinew Studio";
    }

    private async Task OpenAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open a Sinew file",
            AllowMultiple = false,
            FileTypeFilter = [SinewFiles, FilePickerFileTypes.All],
        });
        if (files is not [var picked] || picked.TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            await OpenFileAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus($"Could not open {path}: {ex.Message}");
        }
    }

    /// <summary>Shows <paramref name="path"/> in the editor in place of the current file.</summary>
    internal async Task OpenFileAsync(string path)
    {
        _file = Path.GetFullPath(path);
        string text = await File.ReadAllTextAsync(_file);
        if (NotebookText.IsNotebook(_file))
        {
            // The language server keeps the last script; the notebook's cells are checked when they run.
            ShowNotebook(text);
        }
        else
        {
            _editorDocument.Content = _editor;
            _editor.Text = text;
            _editor.CaretOffset = 0;
            await _language.ReopenAsync(DocumentUri(_file));
        }

        _dirty = false;
        UpdateTitle();
        _factory.SetActiveDockable(_editorDocument);
        SetStatus($"Opened {_file}");
    }

    private async Task SaveAsync(bool saveAs)
    {
        string? path = _file;
        if (path is null || saveAs)
        {
            var picked = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save the Sinew file",
                SuggestedFileName = _file is null ? (IsNotebookOpen ? "untitled.snwnb" : "untitled.snw") : Path.GetFileName(_file),
                DefaultExtension = IsNotebookOpen ? "snwnb" : "snw",
                FileTypeChoices = IsNotebookOpen ? [NotebookFiles] : [SinewFiles],
                ShowOverwritePrompt = true,
            });
            path = picked?.TryGetLocalPath();
            if (path is null)
            {
                return;
            }
        }

        try
        {
            await SaveFileAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus($"Could not save {path}: {ex.Message}");
        }
    }

    /// <summary>Formats the file (when the language server runs), then writes it to <paramref name="path"/>.</summary>
    internal async Task SaveFileAsync(string path)
    {
        path = Path.GetFullPath(path);
        if (IsNotebookOpen)
        {
            await File.WriteAllTextAsync(path, _notebook.Text);
            _file = path;
            _dirty = false;
            UpdateTitle();
            SetStatus($"Saved {path}");
            return;
        }

        await _language.FormatAsync();
        await File.WriteAllTextAsync(path, _editor.Text);
        bool moved = path != _file;
        _file = path;
        _dirty = false;
        UpdateTitle();
        if (moved)
        {
            await _language.ReopenAsync(DocumentUri(path));
        }

        await _language.SavedAsync();
        SetStatus($"Saved {path}");
    }

    private async Task FormatAsync()
    {
        if (!_language.IsConnected)
        {
            SetStatus("Format needs the language server: " + _language.Status);
            return;
        }

        SetStatus(await _language.FormatAsync() ? "Formatted" : "Already formatted");
    }

    private static readonly FilePickerFileType SinewFiles = new("Sinew scripts")
    {
        Patterns = ["*.snw", "*.snwnb"],
        MimeTypes = ["text/plain"],
    };

    private static readonly FilePickerFileType NotebookFiles = new("Sinew notebooks")
    {
        Patterns = ["*.snwnb"],
        MimeTypes = ["text/markdown"],
    };

    private async void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        bool command = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && CancelRun())
        {
            e.Handled = true;
        }
        else if (command && e.Key == Key.O)
        {
            e.Handled = true;
            await OpenAsync();
        }
        else if (command && e.Key == Key.S)
        {
            e.Handled = true;
            await SaveAsync(saveAs: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        }
        else if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Shift) && e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            e.Handled = true;
            await FormatAsync();
        }
    }

    /// <summary>The dock layout, for the smoke test.</summary>
    internal IDock Layout { get; }

    internal TextEditor Editor => _editor;

    internal SessionHost Session => _session;

    internal ConsoleView ConsolePane => _console;

    internal PlotsView PlotsPane => _plots;

    internal ReportsView ReportsPane => _reports;

    /// <summary>Runs code in the console session and shows what it produced in the panes.</summary>
    internal async Task<RunOutcome> RunAsync(string code)
    {
        using var cancel = new CancellationTokenSource();
        _runCancel = cancel;
        StopButton.IsEnabled = true;
        SetStatus("Running… (Esc stops it)");
        _console.BeginRun(code);
        RunOutcome outcome;
        try
        {
            outcome = await _session.RunAsync(code, cancellationToken: cancel.Token);
        }
        catch (OperationCanceledException)
        {
            // Cancelled while waiting for an earlier run to finish.
            outcome = new RunOutcome(code, "", null, SessionHost.CancelledMessage, null, null, null, null) { Cancelled = true };
        }
        finally
        {
            if (_runCancel == cancel)
            {
                _runCancel = null;
                StopButton.IsEnabled = false;
            }
        }

        _console.EndRun(outcome);
        if (outcome.Png is not null)
        {
            _plots.Show(outcome.Png);
            _outputDock.ActiveDockable = _plotsTool;
        }

        if (outcome.Html is not null)
        {
            if (outcome.Png is null)
            {
                // A report: bring the Reports pane forward. Charts stay in Plots, their HTML waits in Reports.
                ShowReportsPane();
            }

            _reports.Show(outcome.Html);
        }

        SetStatus(outcome.Cancelled ? "Stopped" : outcome.Success ? "Ready" : "The last run stopped with an error");
        await RefreshEnvironmentAsync();
        return outcome;
    }

    internal EnvironmentView EnvironmentPane => _environment;

    /// <summary>Reads the session's bindings into the Environment pane, and refreshes open data viewers.</summary>
    internal async Task RefreshEnvironmentAsync()
    {
        var bindings = await _session.GetBindingsAsync();
        _environment.Show(bindings);
        foreach (string name in _dataViews.Keys.ToList())
        {
            if (bindings.Any(b => b.Name == name && b.Type == "table"))
            {
                await ViewTableAsync(name, activate: false);
            }
        }
    }

    /// <summary>Opens the table bound to <paramref name="name"/> in a data viewer tab next to the editor.</summary>
    internal async Task<DataView?> ViewTableAsync(string name, bool activate = true)
    {
        Apache.Arrow.RecordBatch? batch;
        try
        {
            SetStatus($"Reading {name}…");
            batch = await _session.GetTableAsync(name);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetStatus($"Could not read {name}: {ex.Message}");
            return null;
        }

        if (batch is null)
        {
            SetStatus($"{name} is not a table");
            return null;
        }

        if (!_dataViews.TryGetValue(name, out var open) || !(_documents.VisibleDockables?.Contains(open.Document) ?? false))
        {
            var view = new DataView();
            view.WhyRequested += async (table, row) => await RunAsync($"why {table}[{row}]");
            var document = new Document { Id = "Data:" + name, Title = name, Content = view, CanClose = true };
            open = (document, view);
            _dataViews[name] = open;
            _factory.AddDockable(_documents, document);
        }

        open.View.Show(name, batch, _environment.Bindings.FirstOrDefault(b => b.Name == name));
        if (activate)
        {
            // Reading the table tells the engine its row count, which the Environment pane then shows.
            _environment.Show(await _session.GetBindingsAsync());
            _factory.SetActiveDockable(open.Document);
            _factory.SetFocusedDockable(_documents, open.Document);
        }

        SetStatus(_status.StartsWith("Reading ", StringComparison.Ordinal) ? "Ready" : _status);
        return open.View;
    }

    /// <summary>Stops the run in progress, if there is one. Esc and the Stop button do this.</summary>
    internal bool CancelRun()
    {
        if (_runCancel is not { IsCancellationRequested: false } cancel)
        {
            return false;
        }

        cancel.Cancel();
        SetStatus("Stopping…");
        return true;
    }

    internal AgentView AgentPane => _agent;

    /// <summary>Brings the Agent pane to the front.</summary>
    internal void ShowAgentPane()
    {
        var dock = FindDock(Layout, "EnvironmentDock") as IDock;
        var tool = dock?.VisibleDockables?.FirstOrDefault(d => d.Id == "Agent");
        if (dock is not null && tool is not null)
        {
            dock.ActiveDockable = tool;
        }
    }

    private static IDockable? FindDock(IDockable dockable, string id)
    {
        if (dockable.Id == id)
        {
            return dockable;
        }

        return dockable is IDock { VisibleDockables: { } children }
            ? children.Select(child => FindDock(child, id)).FirstOrDefault(found => found is not null)
            : null;
    }

    string? Agents.IAgentHost.ReadOpenFile(string path)
        => Dispatcher.UIThread.Invoke(() => SamePath(path, _file) ? (IsNotebookOpen ? _notebook.Text : _editor.Text) : null);

    bool Agents.IAgentHost.WriteOpenFile(string path, string content)
        => Dispatcher.UIThread.Invoke(() =>
        {
            if (!SamePath(path, _file))
            {
                return false;
            }

            // The agent's edit goes into the editor, unsaved, so it can be read, undone or saved.
            if (IsNotebookOpen)
            {
                _notebook.Load(content);
            }
            else
            {
                _editor.Document.Text = content;
            }

            MarkDirty();
            SetStatus($"The agent edited {Path.GetFileName(path)}; save to keep it");
            return true;
        });

    Task<RunOutcome> Agents.IStudioTools.RunInConsoleAsync(string code) => Dispatcher.UIThread.InvokeAsync(() => RunAsync(code));

    SessionHost Agents.IStudioTools.Session => _session;

    Task<string?> Agents.IAgentHost.AskPermissionAsync(Agents.AgentPermissionRequest request) => _agent.AskPermissionAsync(request);

    private static bool SamePath(string a, string? b)
        => b is not null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the editor shows a notebook rather than a script.</summary>
    internal bool IsNotebookOpen => ReferenceEquals(_editorDocument.Content, _notebook);

    internal NotebookView NotebookPane => _notebook;

    private void MarkDirty()
    {
        if (!_dirty)
        {
            _dirty = true;
            UpdateTitle();
        }
    }

    private void ShowNotebook(string text)
    {
        _notebook.Load(text);
        _editorDocument.Content = _notebook;
        _cellRuns = 0;
    }

    /// <summary>Runs one code cell in the console session and shows its outcome under it.</summary>
    internal async Task RunCellAsync(CellView cell)
    {
        cell.BeginRun();
        var outcome = await RunAsync(cell.Source);
        cell.ShowOutcome(outcome, ++_cellRuns);
    }

    /// <summary>Runs every code cell from the top; stops at the first that fails or is stopped.</summary>
    internal async Task RunAllCellsAsync()
    {
        foreach (var cell in _notebook.CodeCells.ToList())
        {
            await RunCellAsync(cell);
            if (cell.Outcome is { Success: false })
            {
                break;
            }
        }
    }

    /// <summary>
    /// Saves the notebook as an HTML page next to it (notebook.html), run from the top in a fresh engine, and
    /// shows the page in the Reports pane.
    /// </summary>
    internal async Task<string?> RenderNotebookAsync()
    {
        if (_file is null)
        {
            await SaveAsync(saveAs: true);
            if (_file is null)
            {
                return null;
            }
        }

        string target = Path.ChangeExtension(_file, ".html");
        SetStatus("Rendering the notebook…");
        var errors = await SessionHost.RenderNotebookAsync(_notebook.Text, _file, target);
        if (!File.Exists(target))
        {
            SetStatus("Could not render the notebook: " + (errors.FirstOrDefault()?.Message ?? "no page was saved"));
            return null;
        }

        ShowReportsPane();
        _reports.Show(await File.ReadAllTextAsync(target));
        SetStatus(errors.Count == 0 ? $"Saved {target}" : $"Saved {target}; {Plural(errors.Count, "cell")} failed");
        return target;
    }

    /// <summary>Brings the Reports pane to the front, so its web view is created.</summary>
    internal void ShowReportsPane()
    {
        _outputDock.ActiveDockable = _reportsTool;
        _reports.EnsureWebView();
    }

    private async Task RunLineAsync()
    {
        string? code = RunSelection.CodeToRun(_editor.Text, _editor.SelectionStart, _editor.SelectionLength, _editor.CaretOffset);
        if (code is null)
        {
            return;
        }

        if (_editor.SelectionLength == 0)
        {
            // Move to the next line, as RStudio does, so Ctrl+Enter steps through a script.
            var line = _editor.Document.GetLineByOffset(_editor.CaretOffset);
            if (line.NextLine is { } next)
            {
                _editor.CaretOffset = next.Offset;
            }
        }

        await RunAsync(code);
    }

    private async void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        bool command = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (!command || e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            await RunAsync(_editor.Text);
        }
        else
        {
            await RunLineAsync();
        }
    }

    private void SetStatus(string text)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetStatus(text));
            return;
        }

        _status = text;
        int errors = _language.Diagnostics.Count(d => d.IsError);
        int warnings = _language.Diagnostics.Count - errors;
        string problems = IsNotebookOpen
            ? "notebook: errors show under the cells"
            : _language.IsConnected
                ? $"{Plural(errors, "error")}, {Plural(warnings, "warning")}"
                : "no language server";
        StatusText.Text = $"{text}  ·  {problems}  ·  Sinew Studio {StudioInfo.Version}  ·  Sinew engine {StudioInfo.EngineVersion}";
        ToolTip.SetTip(StatusText, "Language server: " + _language.Status);
    }

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    private static TextBlock Placeholder(string text) => new()
    {
        Text = text,
        Margin = new Avalonia.Thickness(12),
        TextWrapping = TextWrapping.Wrap,
        Opacity = 0.7,
    };
}
