using Avalonia;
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
    private readonly EditorTheme _editorTheme;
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
    private readonly DispatcherTimer _notebookCheck;
    private readonly AgentView _agent;
    private readonly ProjectView _files;
    private readonly ContentControl _editorContent = new();
    private readonly Border _diskBar;
    private readonly TextBlock _diskText;
    private readonly DispatcherTimer _diskTimer;
    private FileSystemWatcher? _watcher;
    private string? _project;
    private string? _savedText;
    private SettingsWindow? _settings;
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
        if (file is not null && Directory.Exists(file))
        {
            _project = file.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            file = null;
        }

        _file = file;
        // Questions from scripts (ask, confirm, choose) open a dialog over this window.
        var questions = new DialogUserInput(() => this, text => _console!.WriteOutput(text), () => Dispatcher.UIThread.Post(() => CancelRun()));
        _session = new SessionHost(file is null ? _project : Path.GetDirectoryName(file), questions);

        _editor = new TextEditor
        {
            ShowLineNumbers = true,
            FontSize = 13.5,
            Padding = new Avalonia.Thickness(6, 8, 0, 0),
            Text = file is not null && File.Exists(file) ? File.ReadAllText(file) : SampleCode,
        };
        _savedText = file is not null && File.Exists(file) ? _editor.Text : null;
        _editor.Options.ConvertTabsToSpaces = true;
        _editor.Options.IndentationSize = 2;
        _textMate = _editor.InstallTextMate(new SinewRegistryOptions(EditorTheme.TextMateTheme));
        _textMate.SetGrammar(SinewRegistryOptions.ScopeName);
        _editorTheme = EditorTheme.Track(_editor, _textMate);
        _editor.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        _editor.Document.TextChanged += (_, _) => MarkDirty();
        _notebook = new NotebookView();
        _notebook.Changed += MarkDirty;
        _notebook.Changed += () =>
        {
            _notebookCheck!.Stop();
            _notebookCheck!.Start();
        };
        _notebook.ProblemsChanged += () => SetStatus(_status);
        _notebookCheck = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, async (_, _) =>
        {
            _notebookCheck!.Stop();
            await _language!.NotebookChangedAsync();
        });
        _notebookCheck.Stop();
        _notebook.RunRequested += RunCellAsync;
        _notebook.RunAllRequested += async () => await RunAllCellsAsync();
        _notebook.RenderRequested += async () => await RenderNotebookAsync();
        _language = new LanguageFeatures(_editor, DocumentUri(NotebookText.IsNotebook(file) ? null : file));
        _language.DiagnosticsChanged += () => SetStatus(_status);
        _language.NotebookDiagnostics += _notebook.ShowProblems;

        _console = new ConsoleView();
        _console.Submitted += async (_, code) => await RunAsync(code);
        _session.OutputWritten += _console.WriteOutput;
        _plots = new PlotsView();
        // Charts drawn by show go to Plots as the run reaches them; the run's own value follows when it ends.
        _session.PictureShown += png => Dispatcher.UIThread.Post(() =>
        {
            _plots.Show(png);
            _outputDock!.ActiveDockable = _plotsTool;
        });
        _reports = new ReportsView();
        _environment = new EnvironmentView();
        _environment.ViewRequested += async name => await ViewTableAsync(name);
        _environment.ExplainRequested += async name => await RunAsync($"explain {name}");
        _agent = new AgentView
        {
            Host = this,
            Tools = this,
            Folder = () => _project ?? (_file is null ? _session.BaseDirectory : Path.GetDirectoryName(_file)!),
            OpenFile = () => _file,
        };
        _files = new ProjectView();
        _files.FileOpened += async path => await OpenFromFilesAsync(path);
        _files.OpenFolderRequested += async () => await OpenFolderAsync();

        // A bar over the editor for when the open file changes on disk while it has unsaved changes.
        _diskText = new TextBlock { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var reload = new Button { Content = "Reload" };
        reload.Click += async (_, _) => await ReloadFromDiskAsync(force: true);
        var keep = new Button { Content = "Keep mine", Classes = { "flat" } };
        keep.Click += (_, _) =>
        {
            _diskBar!.IsVisible = false;
            _savedText = ReadDisk(_file);
        };
        var barButtons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6, Children = { reload, keep } };
        DockPanel.SetDock(barButtons, Avalonia.Controls.Dock.Right);
        _diskBar = new Border
        {
            Classes = { "info-bar" },
            IsVisible = false,
            Child = new DockPanel { Children = { barButtons, _diskText } },
        };
        DockPanel.SetDock(_diskBar, Avalonia.Controls.Dock.Top);
        _editorContent.Content = _editor;
        _diskTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _diskTimer.Tick += async (_, _) =>
        {
            _diskTimer.Stop();
            await OnDiskChangedAsync();
        };

        var factory = _factory = new Factory();
        var editorDocument = _editorDocument = new Document
        {
            Id = "Editor",
            Title = file is null ? "untitled.snw" : Path.GetFileName(file),
            Content = new DockPanel { Children = { _diskBar, _editorContent } },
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
            Title = "Files",
            Content = _files,
            CanClose = false,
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
        OpenFolderButton.Click += async (_, _) => await OpenFolderAsync();
        SettingsButton.Click += (_, _) => OpenSettings(SettingsWindow.General);
        _agent.SettingsRequested += () => OpenSettings(SettingsWindow.Agent);
        SaveButton.Click += async (_, _) => await SaveAsync(saveAs: false);
        FormatButton.Click += async (_, _) => await FormatAsync();
        StopButton.Click += (_, _) => CancelRun();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        Commands = BuildCommands();
        Palette.FileChosen += OpenFromFilesAsync;
        Palette.Closed += () => _editor.Focus();
        if (OperatingSystem.IsMacOS())
        {
            NativeMenu.SetMenu(this, BuildMenu());
        }
        SetStatus("Ready");
        UpdateTitle();
        Opened += async (_, _) => await StartLanguageServerAsync();
        _files.Show(_project);
        Watch();
    }

    private Task? _cleanUp;
    private bool _closeAfterCleanUp;

    /// <summary>
    /// Stops the language server and the agent before the window goes away. They used to stop after the program had
    /// begun to exit, which could crash it while it closed; now closing waits for them (a few seconds at most).
    /// </summary>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _closeAfterCleanUp)
        {
            return;
        }

        e.Cancel = true;
        await CleanUpAsync();
        _closeAfterCleanUp = true;
        Close();
    }

    /// <summary>Stops everything the window started. Safe to call more than once.</summary>
    internal Task CleanUpAsync() => _cleanUp ??= CleanUp();

    private async Task CleanUp()
    {
        _diskTimer.Stop();
        _notebookCheck.Stop();
        _watcher?.Dispose();
        _watcher = null;
        await Task.WhenAny(StopServices(), Task.Delay(TimeSpan.FromSeconds(5)));
        _editorTheme.Dispose();
        _textMate.Dispose();
        _notebook.DisposeCells();
        _session.Dispose();

        async Task StopServices()
        {
            try
            {
                await _agent.DisconnectAsync();
                await _language.DisposeAsync();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // Closing anyway.
            }
        }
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

    private static string NotebookUri(string? file)
        => file is null ? "untitled:untitled.snwnb" : new Uri(file).AbsoluteUri;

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
            ShowNotebook(text);
        }
        else
        {
            _editorContent.Content = _editor;
            await _language.CloseNotebookAsync();
            _editor.Text = text;
            _editor.CaretOffset = 0;
            await _language.ReopenAsync(DocumentUri(_file));
        }

        _savedText = text;
        _diskBar.IsVisible = false;
        _dirty = false;
        UpdateTitle();
        _factory.SetActiveDockable(_editorDocument);
        Watch();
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
            _savedText = _notebook.Text;
            await File.WriteAllTextAsync(path, _savedText);
            bool movedNotebook = path != _file;
            _file = path;
            if (movedNotebook)
            {
                await _language.OpenNotebookAsync(NotebookUri(_file), () => _notebook.Text);
            }

            _diskBar.IsVisible = false;
            Watch();
            _dirty = false;
            UpdateTitle();
            SetStatus($"Saved {path}");
            return;
        }

        await _language.FormatAsync();
        _savedText = _editor.Text;
        await File.WriteAllTextAsync(path, _savedText);
        bool moved = path != _file;
        _file = path;
        _diskBar.IsVisible = false;
        Watch();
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
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            if (Palette.IsVisible)
            {
                e.Handled = true;
                Palette.Close();
            }
            else if (CancelRun())
            {
                e.Handled = true;
            }

            return;
        }

        if (Palette.IsVisible && Palette.IsKeyboardFocusWithin)
        {
            return;
        }

        if (Commands.FirstOrDefault(c => c.Shortcut?.Matches(e) == true) is not { } command)
        {
            return;
        }

        // Run line and Run file belong to the script editor: notebook cells, the console and the agent's prompt
        // handle Enter combinations themselves.
        if (command.Shortcut!.Key == Key.Enter && !EditorHasFocus())
        {
            return;
        }

        e.Handled = true;
        await command.Run();
    }

    private bool EditorHasFocus()
        => !IsNotebookOpen && (_editor.IsKeyboardFocusWithin || !(_console.IsKeyboardFocusWithin || _agent.IsKeyboardFocusWithin || _notebook.IsKeyboardFocusWithin || Palette.IsKeyboardFocusWithin));

    /// <summary>Every command, for the palette, the shortcuts and the macOS menu.</summary>
    internal IReadOnlyList<Palette.StudioCommand> Commands { get; }

    private DateTime _lastRun;

    private IReadOnlyList<Palette.StudioCommand> BuildCommands()
    {
        Palette.StudioCommand Command(string category, string title, Palette.Shortcut? shortcut, Func<Task> run) => new(category, title, shortcut, run);
        Func<Task> Sync(Action action) => () =>
        {
            action();
            return Task.CompletedTask;
        };

        var list = new List<Palette.StudioCommand>
        {
            Command("Go", "Go to file…", new(Key.P, Command: true), Sync(ShowFileChooser)),
            Command("Go", "Command palette…", new(Key.P, Command: true, Shift: true), Sync(ShowCommandPalette)),
            Command("Run", "Run line or selection", new(Key.Enter, Command: true), RunLineOnceAsync),
            Command("Run", "Run file", new(Key.Enter, Command: true, Shift: true), RunFileOnceAsync),
            Command("Run", "Stop the run", null, Sync(() => CancelRun())),
            Command("File", "Open file…", new(Key.O, Command: true), OpenAsync),
            Command("File", "Open folder…", new(Key.O, Command: true, Shift: true), OpenFolderAsync),
            Command("File", "Save", new(Key.S, Command: true), () => SaveAsync(saveAs: false)),
            Command("File", "Save as…", new(Key.S, Command: true, Shift: true), () => SaveAsync(saveAs: true)),
            Command("Edit", "Format the file", new(Key.F, Shift: true, Alt: true), FormatAsync),
            Command("View", "Show Plots", null, Sync(() => _outputDock.ActiveDockable = _plotsTool)),
            Command("View", "Show Reports", null, Sync(ShowReportsPane)),
            Command("View", "Show Environment", null, Sync(() => ShowTool("EnvironmentDock", "Environment"))),
            Command("View", "Show the agent", null, Sync(ShowAgentPane)),
            Command("View", "Focus the console", null, Sync(_console.FocusInput)),
            Command("Preferences", "Settings", new(Key.OemComma, Command: true), Sync(() => OpenSettings(SettingsWindow.General))),
            Command("Preferences", "AI agent settings", null, Sync(() => OpenSettings(SettingsWindow.Agent))),
        };
        list.Add(Command("Preferences", "Theme: follow the system", null, Sync(() => StudioSettings.ApplyTheme("system"))));
        foreach (var theme in StudioThemes.All)
        {
            list.Add(Command("Preferences", $"Theme: {theme.Label}", null, Sync(() => StudioSettings.ApplyTheme(theme.Id))));
        }

        return list;
    }

    // A shortcut can reach Studio twice on macOS (the menu and the key event); one run is meant.
    private async Task RunLineOnceAsync()
    {
        if ((DateTime.UtcNow - _lastRun).TotalMilliseconds < 200)
        {
            return;
        }

        _lastRun = DateTime.UtcNow;
        await RunLineAsync();
    }

    private async Task RunFileOnceAsync()
    {
        if ((DateTime.UtcNow - _lastRun).TotalMilliseconds < 200)
        {
            return;
        }

        _lastRun = DateTime.UtcNow;
        if (IsNotebookOpen)
        {
            await RunAllCellsAsync();
        }
        else
        {
            await RunAsync(_editor.Text);
        }
    }

    /// <summary>Opens the palette on the project's files (Ctrl+P).</summary>
    internal void ShowFileChooser()
        => Palette.ShowFiles(Commands, _project ?? (_file is null ? _session.BaseDirectory : Path.GetDirectoryName(_file)!));

    /// <summary>Opens the palette on the commands (Ctrl+Shift+P).</summary>
    internal void ShowCommandPalette() => Palette.ShowCommands(Commands);

    private void ShowTool(string dockId, string toolId)
    {
        if (FindDock(Layout, dockId) is IDock dock && dock.VisibleDockables?.FirstOrDefault(d => d.Id == toolId) is { } tool)
        {
            dock.ActiveDockable = tool;
        }
    }

    /// <summary>The macOS menu bar: the same commands, so Cmd shortcuts reach Studio through the system.</summary>
    private NativeMenu BuildMenu()
    {
        var menu = new NativeMenu();
        foreach (var group in Commands.GroupBy(c => c.Category))
        {
            var items = new NativeMenu();
            foreach (var command in group)
            {
                var item = new NativeMenuItem(command.Title);
                if (command.Shortcut is { } shortcut)
                {
                    item.Gesture = shortcut.Gesture;
                }

                item.Click += async (_, _) => await command.Run();
                items.Items.Add(item);
            }

            menu.Items.Add(new NativeMenuItem(group.Key) { Menu = items });
        }

        return menu;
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
                _ = _language.NotebookChangedAsync();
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

    bool Agents.IAgentHost.MayUse(string path) => MayUse(path);

    /// <summary>Whether the agent may read or change <paramref name="path"/>: inside the project folder, or the open file.</summary>
    internal bool MayUse(string path)
    {
        string full = Path.GetFullPath(path);
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        string? project = _project;
        string? open = Dispatcher.UIThread.CheckAccess() ? _file : Dispatcher.UIThread.Invoke(() => _file);
        return (project is not null && (string.Equals(full, project, comparison) || full.StartsWith(project + Path.DirectorySeparatorChar, comparison)))
            || SamePath(full, open);
    }

    /// <summary>The project folder, or null when none is open.</summary>
    internal string? ProjectFolder => _project;

    internal ProjectView FilesPane => _files;

    /// <summary>Makes <paramref name="folder"/> the project: the Files pane lists it, and the agent may change files in it.</summary>
    internal void OpenFolder(string folder)
    {
        _project = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        _files.Show(_project);
        Watch();
        SetStatus($"Opened the folder {_project}" + (_agent.Session is null ? "" : "; reconnect the agent to work there"));
    }

    private async Task OpenFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Open a project folder", AllowMultiple = false });
        if (folders is [var picked] && picked.TryGetLocalPath() is { } path)
        {
            OpenFolder(path);
        }
    }

    private async Task OpenFromFilesAsync(string path)
    {
        if (!path.EndsWith(".snw", StringComparison.OrdinalIgnoreCase) && !NotebookText.IsNotebook(path))
        {
            SetStatus($"Studio opens Sinew scripts (.snw) and notebooks (.snwnb); {Path.GetFileName(path)} is neither");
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

    /// <summary>Watches the project folder (or the open file's folder) so the Files pane and the editor follow changes on disk.</summary>
    private void Watch()
    {
        string? folder = _project ?? (_file is null ? null : Path.GetDirectoryName(_file));
        if (_watcher is { } old && old.Path == folder && old.IncludeSubdirectories == (_project is not null))
        {
            return;
        }

        _watcher?.Dispose();
        _watcher = null;
        if (folder is null || !Directory.Exists(folder))
        {
            return;
        }

        try
        {
            var watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = _project is not null,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            FileSystemEventHandler changed = (_, _) => Dispatcher.UIThread.Post(() =>
            {
                _diskTimer.Stop();
                _diskTimer.Start();
            });
            watcher.Changed += changed;
            watcher.Created += changed;
            watcher.Deleted += changed;
            watcher.Renamed += (sender, e) => changed(sender, e);
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or PlatformNotSupportedException)
        {
            // Without a watcher the editor still works; changes on disk show when the file is opened again.
        }
    }

    private async Task OnDiskChangedAsync()
    {
        if (_project is not null)
        {
            _files.Show(_project);
        }

        await ReloadFromDiskAsync(force: false);
    }

    private static string? ReadDisk(string? path)
    {
        try
        {
            return path is not null && File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Brings a change on disk to the open file (by the agent or another program) into the editor: at once when it
    /// has no unsaved changes, as one step Ctrl+Z undoes; otherwise a bar asks first, unless <paramref name="force"/>.
    /// </summary>
    internal async Task ReloadFromDiskAsync(bool force)
    {
        string? disk = ReadDisk(_file);
        if (disk is null)
        {
            return;
        }

        string current = IsNotebookOpen ? _notebook.Text : _editor.Text;
        if (disk == current)
        {
            _savedText = disk;
            _diskBar.IsVisible = false;
            if (_dirty)
            {
                _dirty = false;
                UpdateTitle();
            }

            return;
        }

        if (!force && disk == _savedText)
        {
            return;
        }

        if (_dirty && !force)
        {
            _diskText.Text = $"{Path.GetFileName(_file)} changed on disk. Reload it and lose your unsaved changes, or keep yours?";
            _diskBar.IsVisible = true;
            return;
        }

        if (IsNotebookOpen)
        {
            _notebook.Load(disk);
            _ = _language.NotebookChangedAsync();
        }
        else
        {
            int caret = _editor.CaretOffset;
            _editor.Document.Replace(0, _editor.Document.TextLength, disk);
            _editor.CaretOffset = Math.Min(caret, _editor.Document.TextLength);
        }

        _savedText = disk;
        _dirty = false;
        _diskBar.IsVisible = false;
        UpdateTitle();
        SetStatus($"{Path.GetFileName(_file)} changed on disk and was reloaded" + (IsNotebookOpen ? "" : " (Ctrl+Z undoes it)"));
        await Task.CompletedTask;
    }

    Task<string?> Agents.IAgentHost.AskPermissionAsync(Agents.AgentPermissionRequest request) => _agent.AskPermissionAsync(request);

    private static bool SamePath(string a, string? b)
        => b is not null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the editor shows a notebook rather than a script.</summary>
    internal bool IsNotebookOpen => ReferenceEquals(_editorContent.Content, _notebook);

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
        _editorContent.Content = _notebook;
        _cellRuns = 0;
        _ = _language.OpenNotebookAsync(NotebookUri(_file), () => _notebook.Text);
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
            await RunFileOnceAsync();
        }
        else
        {
            await RunLineOnceAsync();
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
        var diagnostics = IsNotebookOpen ? _notebook.Problems : _language.Diagnostics;
        int errors = diagnostics.Count(d => d.IsError);
        int warnings = diagnostics.Count - errors;
        string problems = _language.IsConnected
                ? $"{Plural(errors, "error")}, {Plural(warnings, "warning")}"
                : "No language server";
        StatusText.Text = text;
        ProblemsText.Text = problems;
        VersionText.Text = $"Studio {StudioInfo.Version}  ·  Sinew {StudioInfo.EngineVersion}";
        ToolTip.SetTip(ProblemsText, "Language server: " + _language.Status);
        bool busy = text.StartsWith("Running", StringComparison.Ordinal) || text.StartsWith("Stopping", StringComparison.Ordinal) || text.EndsWith('…');
        bool failed = text.Contains("error", StringComparison.OrdinalIgnoreCase) || text.StartsWith("Could not", StringComparison.Ordinal);
        StatusDot.Classes.Set("busy", busy);
        StatusDot.Classes.Set("failed", failed && !busy);
    }

    /// <summary>The status line's text, for the smoke test.</summary>
    internal string StatusLine => $"{StatusText.Text}  ·  {ProblemsText.Text}  ·  {VersionText.Text}";

    /// <summary>Opens the Settings window at <paramref name="section"/>, or brings the open one forward.</summary>
    internal SettingsWindow OpenSettings(string section)
    {
        if (_settings is { } open)
        {
            open.ShowSection(section);
            open.Activate();
            return open;
        }

        var settings = _settings = new SettingsWindow(_agent, section);
        settings.Closed += (_, _) =>
        {
            _settings = null;
            _agent.Refresh();
        };
        settings.Show(this);
        return settings;
    }

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";
}
