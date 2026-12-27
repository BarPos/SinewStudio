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
using Sinew.Studio.Completion;
using Sinew.Studio.Editor;
using Sinew.Studio.Notebooks;
using Sinew.Studio.Previews;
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
    private readonly HelpView _help;
    private readonly ReportsView _reports;
    private readonly EnvironmentView _environment;
    private readonly Factory _factory;
    private DocumentDock _documents = null!;
    private readonly Dictionary<string, (Tool Tool, string Home)> _tools = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Document Document, DataView View)> _dataViews = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Document Document, ValueView View)> _valueViews = new(StringComparer.Ordinal);
    private Document _editorDocument = null!;
    private readonly List<OpenFile> _openFiles = [];
    private OpenFile _active = null!;
    private readonly SinewRegistryOptions _registry;
    private readonly Grid _markdownSplit;
    private readonly HelpView _preview;
    private readonly DispatcherTimer _previewTimer;
    private bool _switching;
    private OpenFile? _closingConfirmed;
    private readonly DockPanel _editorPanel;
    private readonly LanguageFeatures _language;
    private readonly NotebookView _notebook;
    private readonly InlineCompletion _inline;
    private readonly AgentEdits _agentEdits;
    private (ICompletionProvider? Provider, CompletionSettings Settings)? _completionSource;
    private readonly DispatcherTimer _notebookCheck;
    private readonly AgentView _agent;
    private readonly ProjectView _files;
    private readonly TasksView _tasks;
    private readonly TestsView _tests;
    private readonly SnapshotsView _snapshots;
    private readonly DatabasesView _databases;
    private readonly LiveView _live;
    private readonly GitView _git;
    private readonly PackagesView _packages;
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
        _session = new SessionHost(file is null ? _project : Path.GetDirectoryName(file), questions, _project);

        string? startText = file is not null && File.Exists(file) ? File.ReadAllText(file) : null;
        var first = AddOpenFile(file, startText ?? SampleCode, startText);
        _active = first;
        _editor = new TextEditor
        {
            ShowLineNumbers = true,
            FontSize = 13.5,
            Padding = new Avalonia.Thickness(6, 8, 0, 0),
            Document = first.Text,
        };
        _savedText = startText;
        _editor.Options.ConvertTabsToSpaces = true;
        _editor.Options.IndentationSize = 2;
        _registry = new SinewRegistryOptions(EditorTheme.TextMateTheme);
        _textMate = _editor.InstallTextMate(_registry);
        _agentEdits = new AgentEdits(_editor);
        _editor.TextArea.TextEntering += (_, _) => _lastTyped = DateTime.UtcNow;
        _textMate.SetGrammar(_registry.ScopeFor(first.Kind == FileKind.Notebook ? null : file) ?? SinewRegistryOptions.ScopeName);
        _editorTheme = EditorTheme.Track(_editor, _textMate);
        _editor.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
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
        _notebook.RenderToRequested += async extension => await RenderNotebookAsync(extension);
        _language = new LanguageFeatures(_editor, first.Kind == FileKind.Sinew ? DocumentUri(file) : null);
        _language.DiagnosticsChanged += () => SetStatus(_status);
        _language.NotebookDiagnostics += _notebook.ShowProblems;
        _inline = new InlineCompletion(
            _editor,
            () => CompletionSource,
            CompletionNamesAsync,
            () => _file is null ? "untitled.snw" : Path.GetFileName(_file),
            () => _language.IsCompletionOpen || !_language.IsSinewFile);
        _inline.Busy += busy =>
        {
            if (busy)
            {
                SetStatus("Asking for an AI suggestion…");
            }
            else
            {
                SetStatus(_inline.LastError is { } error ? "AI completion failed: " + error : _inline.Suggestion is null ? "No AI suggestion" : "AI suggestion: Tab accepts it, Esc hides it");
            }
        };

        _console = new ConsoleView();
        _console.Submitted += async (_, code) => await RunAsync(code);
        _console.SavedFileOpened += async path => await OpenSavedAsync(path);
        _session.OutputWritten += _console.WriteOutput;
        _plots = new PlotsView();
        _help = new HelpView();
        _help.RunRequested += async code => await RunAsync(code);
        // Charts drawn by show go to Plots as the run reaches them; the run's own value follows when it ends.
        _session.PictureShown += png => Dispatcher.UIThread.Post(() =>
        {
            _plots.Show(png);
            ShowTool("Plots");
        });
        _reports = new ReportsView();
        _environment = new EnvironmentView();
        _environment.ViewRequested += async name => await ViewTableAsync(name);
        _environment.ExplainRequested += async name => await RunAsync($"explain {name}");
        _environment.ShowRequested += async name => await RunAsync($"show {name}");
        _environment.PageRequested += async name => await RunAsync(name);
        _environment.TextRequested += async name => await ViewValueAsync(name);
        _environment.RemoveRequested += async names => await RemoveValuesAsync(names);
        _environment.ClearRequested += async () => await ClearEnvironmentAsync(confirm: true);
        _environment.ImportRequested += async () => await ImportDataAsync();
        _agent = new AgentView
        {
            Host = this,
            Tools = this,
            Folder = () => _project ?? (_file is null ? _session.BaseDirectory : Path.GetDirectoryName(_file)!),
            OpenFile = EditorState,
        };
        _files = new ProjectView();
        _files.FileOpened += async path => await OpenFromFilesAsync(path);
        _files.OpenFolderRequested += async () => await OpenFolderAsync();
        _files.ActionRequested += async (action, path) => await OnFileActionAsync(action, path);
        _files.MemberState = folder => OpenProject is not { IsSolution: true } solution || SamePath(folder, solution.Folder) || !File.Exists(Path.Combine(folder, Projects.SinewProject.FileName))
            ? null
            : IsMember(folder);
        _tasks = new TasksView();
        _tasks.ManageItems = ManageMenuItems;
        _tasks.MemberOpened += async folder =>
        {
            if (Projects.SinewProject.Load(folder)?.Entry is { } entry && File.Exists(Path.Combine(folder, entry)))
            {
                await OpenFileAsync(Path.Combine(folder, entry));
            }
            else if (File.Exists(Path.Combine(folder, Projects.SinewProject.FileName)))
            {
                await OpenFileAsync(Path.Combine(folder, Projects.SinewProject.FileName));
            }
        };
        _tasks.RunStarted += () => ShowTool("Tasks");
        _tasks.AddTaskRequested += async () => await AddTaskAsync();
        _tasks.EditTasksRequested += () => OpenProjectSettings(ProjectSettingsWindow.TasksPage);
        _tasks.RemoveTaskRequested += async name => await RemoveTaskAsync(name);
        _tests = new TestsView();
        _tests.NewTestRequested += async () => await NewTestAsync();
        _tests.FileOpened += async path => await OpenFromFilesAsync(path);
        _tests.RunStarted += () => ShowTool("Tests");
        _snapshots = new SnapshotsView
        {
            Script = () => _active.Path is { } path && _active.Kind == FileKind.Sinew && !_active.Dirty ? path : null,
            ConfirmRemove = async snapshot => await Dialogs.ChooseAsync(this, "Delete the snapshot",
                $"Delete the snapshot {snapshot.Name} and the copies of the data it kept? This cannot be undone.", "Delete", "Cancel") == "Delete",
        };
        _snapshots.RunStarted += () => ShowTool("Snapshots");
        _live = new LiveView
        {
            Script = () => _active.Path is { } path && _active.Kind == FileKind.Sinew && !_active.Dirty ? path : null,
            ProjectFolder = () => _project,
        };
        _live.Started += () => ShowTool("Live");
        _git = new GitView();
        _git.FileOpened += async path => await OpenFromFilesAsync(path);
        _packages = new PackagesView
        {
            AllowPlugin = AllowPluginAsync,
            InsertCode = InsertLine,
        };
        _packages.Changed += async () => await OnPackagesChangedAsync();
        _packages.Listed += ShowPackagePages;
        // Commits made elsewhere (a terminal, another app) show when the window comes back to the front.
        Activated += (_, _) => _ = _git.RefreshAsync();
        _databases = new DatabasesView
        {
            RunCode = RunDatabaseCodeAsync,
            ViewTable = async name => await ViewTableAsync(name),
            InsertCode = InsertLine,
        };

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
        _editorPanel = new DockPanel { Children = { _diskBar, _editorContent } };
        _editorContent.Content = _editor;

        // Markdown files get a preview beside the editor, updated as you type.
        _preview = new HelpView(preview: true);
        _preview.RunRequested += async code => await RunAsync(code);
        _preview.FileLinkFollowed += async (path, _) => await OpenFromFilesAsync(path);
        _previewTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) =>
        {
            _previewTimer!.Stop();
            UpdatePreview();
        });
        _previewTimer.Stop();
        _markdownSplit = new Grid { ColumnDefinitions = new ColumnDefinitions("*,4,*") };
        var previewSplitter = new GridSplitter { ResizeDirection = Avalonia.Controls.GridResizeDirection.Columns };
        Grid.SetColumn(previewSplitter, 1);
        var previewBorder = new Border { Child = _preview, Classes = { "preview" } };
        Grid.SetColumn(previewBorder, 2);
        _markdownSplit.Children.Add(previewSplitter);
        _markdownSplit.Children.Add(previewBorder);
        first.Host.Content = _editorPanel;
        _diskTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _diskTimer.Tick += async (_, _) =>
        {
            _diskTimer.Stop();
            await OnDiskChangedAsync();
        };

        var factory = _factory = new Factory
        {
            // A pane dragged out of the window floats in a window of its own. Without these Dock has no window to
            // put it in, and the pane disappeared.
            HostWindowLocator = new Dictionary<string, Func<IHostWindow?>>
            {
                [nameof(IDockWindow)] = () => new Dock.Avalonia.Controls.HostWindow(),
            },
            DefaultHostWindowLocator = () =>
            {
                var host = new Dock.Avalonia.Controls.HostWindow();
                Views.TabStripScrolling.Attach(host);
                return host;
            },
        };
        factory.WindowClosed += (_, _) => Dispatcher.UIThread.Post(RestoreMissing);
        Views.TabStripScrolling.Attach(this);
        factory.ActiveDockableChanged += (_, e) =>
        {
            if (!_switching && FileOf(e.Dockable) is { } picked && picked != _active)
            {
                Dispatcher.UIThread.Post(async () => await ActivateAsync(picked));
            }
        };
        factory.DockableClosing += (_, e) =>
        {
            if (FileOf(e.Dockable) is { } closing && (closing == _active ? _dirty : closing.Dirty) && closing != _closingConfirmed)
            {
                e.Cancel = true;
                Dispatcher.UIThread.Post(async () => await CloseFileAsync(closing));
            }
        };
        factory.DockableClosed += (_, e) =>
        {
            ForgetPreview(e.Dockable);
            if (FileOf(e.Dockable) is { } closed)
            {
                Dispatcher.UIThread.Post(async () => await ForgetFileAsync(closed));
            }
        };
        var root = BuildLayout();

        if (first.Kind == FileKind.Notebook)
        {
            ShowNotebook(first.NotebookText ?? "");
        }
        else
        {
            ShowEditorFor(first);
        }

        factory.InitLayout(root);
        DockHost.Factory = factory;
        DockHost.Layout = root;

        RunLineButton.Click += async (_, _) => await RunLineAsync();
        RunFileButton.Click += async (_, _) =>
        {
            if (IsNotebookOpen)
            {
                await RunAllCellsAsync();
            }
            else
            {
                await RunFromEditorAsync(_editor.Text);
            }
        };
        OpenButton.Click += async (_, _) => await OpenAsync();
        OpenFolderButton.Click += async (_, _) => await OpenFolderAsync();
        var projectMenu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        // Filled before it opens: items added while a menu opens are not shown.
        ProjectButton.Click += (_, _) =>
        {
            Ui.Fill(projectMenu, ManageMenuItems());
            projectMenu.ShowAt(ProjectButton);
        };
        ProjectFlyout = projectMenu;
        SettingsButton.Click += (_, _) => OpenSettings(SettingsWindow.General);
        _agent.SettingsRequested += () => OpenSettings(SettingsWindow.Agent);
        SaveButton.Click += async (_, _) => await SaveAsync(saveAs: false);
        FormatButton.Click += async (_, _) => await FormatAsync();
        StopButton.Click += (_, _) => CancelRun();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        SetUpComforts();
        Commands = BuildCommands();
        SetUpEditorMenu();
        Palette.FileChosen += OpenFromFilesAsync;
        Palette.Closed += () => _editor.Focus();
        if (OperatingSystem.IsMacOS())
        {
            NativeMenu.SetMenu(this, BuildMenu());
        }

        SetStatus("Ready");
        UpdateTitle();
        Opened += async (_, _) => await StartLanguageServerAsync();
        Opened += async (_, _) => await ReopenLastAsync();
        Opened += async (_, _) =>
        {
            // A while after start, so the check never slows opening; the smoke test checks against its own server.
            if (!App.Options.SmokeTest)
            {
                await Task.Delay(TimeSpan.FromSeconds(8));
                await CheckForUpdatesAsync(automatic: true);
            }
        };
        ShowProject();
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
        if (_cleanUp is null && !await ConfirmCloseAsync())
        {
            return;
        }

        RememberOpenFiles();
        await CleanUpAsync();
        _closeAfterCleanUp = true;
        Close();
    }

    /// <summary>Stops everything the window started. Safe to call more than once.</summary>
    internal Task CleanUpAsync() => _cleanUp ??= CleanUp();

    private async Task CleanUp()
    {
        _diskTimer.Stop();
        _tasks.Stop();
        _tests.Stop();
        _snapshots.Stop();
        _live.Stop();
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
        _active.Dirty = _dirty;
        string name = _active.Name;
        _active.Tab.Title = _dirty ? name + " •" : name;
        Title = $"{name}{(_dirty ? " •" : "")} - Sinew Studio";
    }

    private async Task OpenAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open files",
            AllowMultiple = true,
            FileTypeFilter = [FilePickerFileTypes.All, SinewFiles],
        });
        foreach (var picked in files)
        {
            if (picked.TryGetLocalPath() is not { } path)
            {
                continue;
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
    }

    /// <summary>Starts a new, unsaved script in a new tab.</summary>
    internal async Task NewScriptAsync(string text = "", bool force = false)
    {
        var open = AddOpenFile(null, text, text);
        _factory.AddDockable(_documents, open.Tab);
        await ActivateAsync(open);
        SetStatus("New file");
        _editor.Focus();
    }

    /// <summary>
    /// Shows <paramref name="path"/> in a tab of its own: the tab it already has when it is open, else a new one next
    /// to the others (replacing an empty untitled file). PDFs and pictures show as pages (an SVG drawing as text when
    /// <paramref name="asText"/> is set); a Word or Excel file opens in its own program.
    /// </summary>
    internal async Task OpenFileAsync(string path, bool asText = false)
    {
        string full = Path.GetFullPath(path);
        if (_openFiles.FirstOrDefault(f => SamePath(full, f.Path)) is { } already)
        {
            await ActivateAsync(already);
            return;
        }

        if (!asText && File.Exists(full))
        {
            if (PreviewFile.CanPreview(full))
            {
                OpenPreview(full);
                return;
            }

            if (PreviewFile.OpensElsewhere(full) && !App.Options.SmokeTest)
            {
                OpenElsewhere(full);
                return;
            }
        }

        if (!OpenFile.LooksLikeText(full))
        {
            SetStatus($"{Path.GetFileName(full)} is not a text file, so the editor cannot show it");
            return;
        }

        string text = await File.ReadAllTextAsync(full);
        var blank = _active is { IsBlank: true } && !_dirty ? _active : null;
        var open = AddOpenFile(full, text, text);
        _factory.AddDockable(_documents, open.Tab);
        await ActivateAsync(open);
        if (blank is not null && blank != open)
        {
            _closingConfirmed = blank;
            _factory.CloseDockable(blank.Tab);
        }

        SetStatus($"Opened {full}");
    }

    /// <summary>The files open in tabs, in the order they were opened.</summary>
    internal IReadOnlyList<OpenFile> OpenFiles => _openFiles;

    /// <summary>The file in the active tab.</summary>
    internal OpenFile ActiveFile => _active;

    /// <summary>Closes a file's tab as its close button does: a file with unsaved changes asks first.</summary>
    internal void CloseTab(OpenFile open) => _factory.CloseDockable(open.Tab);

    private OpenFile AddOpenFile(string? path, string text, string? savedText)
    {
        var open = new OpenFile(path, OpenFile.KindOf(path), text, savedText);
        // Typing marks the file changed; switching tabs swaps documents and raises no change.
        open.Text.TextChanged += (_, _) =>
        {
            if (!_switching && _active == open)
            {
                MarkDirty();
                if (open.Kind == FileKind.Markdown)
                {
                    _previewTimer.Stop();
                    _previewTimer.Start();
                }
            }
        };
        _openFiles.Add(open);
        return open;
    }

    private OpenFile? FileOf(IDockable? dockable) => _openFiles.FirstOrDefault(f => ReferenceEquals(f.Tab, dockable));

    /// <summary>Puts <paramref name="open"/> in the editor: its text, caret, unsaved changes, highlighting and checks.</summary>
    internal async Task ActivateAsync(OpenFile open)
    {
        if (open == _active && ReferenceEquals(open.Host.Content, _editorPanel))
        {
            _factory.SetActiveDockable(open.Tab);
            return;
        }

        _switching = true;
        try
        {
            // Keep what the tab being left holds.
            var leaving = _active;
            leaving.Dirty = _dirty;
            leaving.SavedText = _savedText;
            if (IsNotebookOpen)
            {
                leaving.NotebookText = _notebook.Text;
            }
            else
            {
                leaving.Caret = _editor.CaretOffset;
            }

            leaving.Host.Content = null;
            _active = open;
            open.Host.Content = _editorPanel;
            _editorDocument = open.Tab;
            _file = open.Path;
            _savedText = open.SavedText;
            _dirty = open.Dirty;
            _diskBar.IsVisible = false;
            if (open.Kind == FileKind.Notebook)
            {
                ShowNotebook(open.NotebookText ?? "");
                await _language.ReopenAsync(null);
            }
            else
            {
                await _language.CloseNotebookAsync();
                ShowEditorFor(open);
                await _language.ReopenAsync(open.Kind == FileKind.Sinew ? DocumentUri(open.Path) : null);
            }

            _factory.SetActiveDockable(open.Tab);
        }
        finally
        {
            _switching = false;
        }

        UpdateTitle();
        Watch();
        SetStatus(_status);
    }

    /// <summary>Shows a script or text file in the editor, with its grammar, and Markdown with its preview.</summary>
    private void ShowEditorFor(OpenFile open)
    {
        if (!ReferenceEquals(_editor.Document, open.Text))
        {
            _editor.Document = open.Text;
        }

        _editor.CaretOffset = Math.Min(open.Caret, open.Text.TextLength);
        _textMate.SetGrammar(_registry.ScopeFor(open.Path ?? "untitled.snw") ?? SinewRegistryOptions.PlainScopeName);
        if (open.Kind == FileKind.Markdown)
        {
            _editorContent.Content = null;
            _markdownSplit.Children.Remove(_editor);
            Grid.SetColumn(_editor, 0);
            _markdownSplit.Children.Insert(0, _editor);
            _editorContent.Content = _markdownSplit;
            UpdatePreview();
        }
        else
        {
            _markdownSplit.Children.Remove(_editor);
            _editorContent.Content = _editor;
        }
    }

    private void UpdatePreview()
    {
        if (_active.Kind == FileKind.Markdown)
        {
            _preview.ShowMarkdown(_active.Text.Text, _active.Path is null ? _project : Path.GetDirectoryName(_active.Path));
        }
    }

    /// <summary>The Markdown preview beside the editor, for the smoke test.</summary>
    internal HelpView MarkdownPreview => _preview;

    /// <summary>Asks whether to save a changed file before its tab closes; closes it unless cancelled.</summary>
    private async Task CloseFileAsync(OpenFile open)
    {
        await ActivateAsync(open);
        string? choice = await Views.Dialogs.ChooseAsync(this, "Close " + open.Name, $"{open.Name} has unsaved changes.", "Save", "Don't save", "Cancel");
        if (choice is null or "Cancel")
        {
            return;
        }

        if (choice == "Save")
        {
            await SaveAsync(saveAs: false);
            if (_dirty)
            {
                return; // Save as was cancelled
            }
        }

        _closingConfirmed = open;
        _factory.CloseDockable(open.Tab);
    }

    /// <summary>Drops a closed tab's file; when it was the one shown, the editor moves to another tab (or a new file).</summary>
    private async Task ForgetFileAsync(OpenFile closed)
    {
        RememberClosed(closed);
        if (_closingConfirmed == closed)
        {
            _closingConfirmed = null;
        }

        if (!_openFiles.Remove(closed) || closed != _active)
        {
            return;
        }

        closed.Host.Content = null;
        var next = _openFiles.LastOrDefault();
        if (next is null)
        {
            next = AddOpenFile(null, "", "");
            _factory.AddDockable(_documents, next.Tab);
        }

        await ActivateAsync(next);
    }

    private async Task SaveAsync(bool saveAs)
    {
        string? path = _file;
        if (path is null || saveAs)
        {
            var picked = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save " + _active.Name,
                SuggestedFileName = _active.Name,
                DefaultExtension = _active.Kind switch
                {
                    FileKind.Notebook => "snwnb",
                    FileKind.Sinew => "snw",
                    _ => Path.GetExtension(_active.Name).TrimStart('.'),
                },
                FileTypeChoices = _active.Kind switch
                {
                    FileKind.Notebook => [NotebookFiles],
                    FileKind.Sinew => [SinewFiles],
                    _ => [FilePickerFileTypes.All],
                },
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
            _ = _git.RefreshAsync();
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
            _active.Path = path;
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
        _active.Path = path;
        _active.SavedText = _savedText;
        _diskBar.IsVisible = false;
        Watch();
        _dirty = false;
        UpdateTitle();
        if (moved)
        {
            // Save as can turn an untitled script into Markdown or another kind of file.
            _active.Kind = OpenFile.KindOf(path) == FileKind.Notebook ? FileKind.Text : OpenFile.KindOf(path);
            ShowEditorFor(_active);
            await _language.ReopenAsync(_active.Kind == FileKind.Sinew ? DocumentUri(path) : null);
        }

        await _language.SavedAsync();
        SetStatus($"Saved {path}");
    }

    /// <summary>Asks for a new name for the name under the cursor and renames it everywhere in the file (F2).</summary>
    internal async Task<int> RenameSymbolAsync(string? newName)
    {
        if (_active.Kind != FileKind.Sinew)
        {
            SetStatus("Rename works in Sinew files");
            return 0;
        }

        try
        {
            string name = await _language.RenameTargetAsync();
            newName ??= await Dialogs.AskTextAsync(this, "Rename", $"New name for {name}, everywhere in this file:", name, "Rename");
            if (string.IsNullOrWhiteSpace(newName) || newName.Trim() == name)
            {
                return 0;
            }

            int count = await _language.RenameAsync(newName.Trim());
            SetStatus($"Renamed {name} to {newName.Trim()} in {count} place{(count == 1 ? "" : "s")}; Ctrl+Z undoes it");
            return count;
        }
        catch (Lsp.LspException ex)
        {
            SetStatus(ex.Message.StartsWith("unknown method", StringComparison.Ordinal) ? "Rename needs a newer sinew" : ex.Message);
            return 0;
        }
    }

    private Task RenameSymbolAsync() => RenameSymbolAsync(null);

    private async Task GoToDefinitionAsync()
    {
        if (_active.Kind != FileKind.Sinew || !await _language.GoToDefinitionAsync())
        {
            SetStatus("No definition here: go to definition works on names this file binds");
        }
    }

    /// <summary>Marks every place of the name under the cursor and lists them in a menu that jumps to each (Shift+F12).</summary>
    internal async Task<IReadOnlyList<Editor.SymbolPlace>> FindReferencesAsync(bool showMenu)
    {
        var places = _active.Kind == FileKind.Sinew ? await _language.PlacesAtCaretAsync() : [];
        if (places.Count == 0)
        {
            SetStatus("No references here: find references works on names this file binds");
            return places;
        }

        await _language.HighlightAtCaretAsync();
        var document = _editor.Document;
        string name = document.GetText(places[0].Start, places[0].Length);
        SetStatus($"{name}: {places.Count} place{(places.Count == 1 ? "" : "s")}, bound on line{(places.Count(p => p.IsBinding) == 1 ? "" : "s")} {string.Join(", ", places.Where(p => p.IsBinding).Select(p => document.GetLineByOffset(p.Start).LineNumber))}");
        if (showMenu)
        {
            var menu = new MenuFlyout
            {
                // Under the cursor: anchored at the editor's top left, moved to the caret.
                Placement = Avalonia.Controls.PlacementMode.AnchorAndGravity,
                PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.TopLeft,
                PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.BottomRight,
            };
            Ui.Fill(menu, [.. places.Select(place =>
            {
                var line = document.GetLineByOffset(place.Start);
                string text = document.GetText(line.Offset, line.Length).Trim();
                if (text.Length > 60)
                {
                    text = text[..57] + "…";
                }

                return (MenuItem?)Ui.Item($"{line.LineNumber}{(place.IsBinding ? " (bound)" : "")}:  {text}", () =>
                {
                    _editor.CaretOffset = place.Start;
                    _editor.TextArea.Caret.BringCaretToView();
                    _editor.Focus();
                });
            })]);
            var caret = _editor.TextArea.Caret.CalculateCaretRectangle();
            var at = _editor.TextArea.TextView.TranslatePoint(caret.BottomLeft - _editor.TextArea.TextView.ScrollOffset, _editor) ?? default;
            menu.HorizontalOffset = at.X;
            menu.VerticalOffset = at.Y;
            menu.ShowAt(_editor);
        }

        return places;
    }

    private Task FindReferencesAsync() => FindReferencesAsync(showMenu: true);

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
    internal IReadOnlyList<Palette.StudioCommand> Commands { get; private set; }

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
            Command("File", "New file", new(Key.N, Command: true), () => NewScriptAsync()),
            Command("File", "Open file…", new(Key.O, Command: true), OpenAsync),
            Command("File", "Open folder…", new(Key.O, Command: true, Shift: true), OpenFolderAsync),
            Command("File", "Save", new(Key.S, Command: true), () => SaveAsync(saveAs: false)),
            Command("File", "Save as…", new(Key.S, Command: true, Shift: true), () => SaveAsync(saveAs: true)),
            Command("Edit", "Format the file", new(Key.F, Shift: true, Alt: true), FormatAsync),
            Command("Edit", "Suggest code with AI (Alt+\\)", null, () => _inline.RequestAsync()),
            Command("Edit", "Rename the name…", new(Key.F2), RenameSymbolAsync),
            Command("Go", "Go to definition", new(Key.F12), GoToDefinitionAsync),
            Command("Go", "Find references", new(Key.F12, Shift: true), FindReferencesAsync),
            Command("View", "Show Plots", null, Sync(() => ShowTool("Plots"))),
            Command("View", "Show Reports", null, Sync(ShowReportsPane)),
            Command("View", "Show Environment", null, Sync(() => ShowTool("Environment"))),
            Command("Session", "Clear the environment (remove every value)", null, () => ClearEnvironmentAsync(confirm: true)),
            Command("Session", "Import a data file…", null, () => ImportDataAsync()),
            Command("View", "Show Files", null, Sync(() => ShowTool("Project"))),
            Command("View", "Show Tasks", null, Sync(() => ShowTool("Tasks"))),
            Command("View", "Show Tests", null, Sync(() => ShowTool("Tests"))),
            Command("View", "Show Snapshots", null, Sync(() => ShowTool("Snapshots"))),
            Command("View", "Show Databases", null, Sync(() => ShowTool("Databases"))),
            Command("View", "Show Live", null, Sync(() => ShowTool("Live"))),
            Command("Run", "Run the file live (redraw when its data changes)", null, async () => await _live.StartAsync()),
            Command("Run", "Stop the live run", null, Sync(_live.Stop)),
            Command("View", "Show Git", null, Sync(() => ShowTool("Git"))),
            Command("View", "Show Packages", null, Sync(() => ShowTool("Packages"))),
            Command("Project", "Upgrade every package", null, async () => await _packages.UpgradeAsync([])),
            Command("Project", "Install the packages sinew.lock lists", null, async () => await _packages.InstallAsync()),
            Command("Git", "Commit the staged files", null, async () =>
            {
                ShowTool("Git");
                await _git.CommitAsync();
            }),
            Command("Git", "Stage every change", null, async () => await _git.StageAllAsync()),
            Command("Run", "Run the file with a snapshot of its inputs", null, async () => await _snapshots.TakeAsync()),
            Command("Notebook", "Render to PDF", null, async () => await RenderNotebookAsync(".pdf")),
            Command("Notebook", "Render to Word", null, async () => await RenderNotebookAsync(".docx")),
            Command("Run", "Run all tests", null, async () => await _tests.RunAsync()),
            Command("Run", "Run the project", null, async () => await _tasks.RunAsync(["run"], "Run the project")),
            Command("View", "Show the console", null, Sync(() => ShowTool("Console"))),
            Command("View", "Reset layout", null, Sync(ResetLayout)),
            Command("View", "Show the agent", null, Sync(ShowAgentPane)),
            Command("View", "Focus the console", null, Sync(_console.FocusInput)),
            Command("View", "Focus the editor", null, Sync(FocusEditor)),
            Command("Console", "Clear the console", null, Sync(_console.Clear)),
            Command("Console", "Start a new session", null, async () => await NewSessionAsync()),
            Command("Edit", "Comment or uncomment lines", null, Sync(ToggleComment)),
            Command("Edit", "Insert a pipe ( | )", null, Sync(InsertPipe)),
            Command("Preferences", "Keyboard shortcuts", null, Sync(() => OpenSettings(SettingsWindow.Keyboard))),
            Command("Preferences", "Settings", new(Key.OemComma, Command: true), Sync(() => OpenSettings(SettingsWindow.General))),
            Command("Help", "Check for updates…", null, async () => await CheckForUpdatesAsync(automatic: false)),
            Command("Help", "Show the Sinew reference", null, ShowHelpAsync),
            Command("Help", "Third-party licences", null, () => { ShowLicences(); return Task.CompletedTask; }),
            Command("Help", "Look up the word at the cursor", new(Key.F1), LookUpAsync),
            Command("Preferences", "AI agent settings", null, Sync(() => OpenSettings(SettingsWindow.Agent))),
            Command("Preferences", "AI completion settings", null, Sync(() => OpenSettings(SettingsWindow.Completion))),
        };
        list.Add(Command("Preferences", "Theme: follow the system", null, Sync(() => StudioSettings.ApplyTheme("system"))));
        foreach (var theme in StudioThemes.All)
        {
            list.Add(Command("Preferences", $"Theme: {theme.Label}", null, Sync(() => StudioSettings.ApplyTheme(theme.Id))));
        }

        list.AddRange(ProjectCommands());
        list.AddRange(ComfortCommands());
        _defaultCommands = list;
        return Keymaps.Keymap.Apply(list, Keymaps.Keymap.LoadPreset(), Keymaps.Keymap.LoadOwn());
    }

    private IReadOnlyList<Palette.StudioCommand> _defaultCommands = [];

    internal HelpView HelpPane => _help;

    private async Task ShowHelpAsync()
    {
        ShowTool("Help");
        await _help.LoadAsync();
    }

    /// <summary>Shows the reference for the name at the cursor (F1): a verb's or function's own section when it has one.</summary>
    internal async Task LookUpAsync()
    {
        ShowTool("Help");
        string word = IsNotebookOpen ? "" : Sinew.Studio.Editor.Words.At(_editor.Text, _editor.SelectionLength > 0 ? _editor.SelectionStart : _editor.CaretOffset);
        if (_editor.SelectionLength is > 0 and < 60)
        {
            word = _editor.SelectedText.Trim();
        }

        if (word.Length == 0)
        {
            await _help.LoadAsync();
            return;
        }

        if (!await _help.LookUpAsync(word))
        {
            SetStatus($"Nothing in the Sinew reference about {word}");
        }
    }

    /// <summary>Every command with Studio's own keys, before the keymap; Settings shows what a preset changes.</summary>
    internal IReadOnlyList<Palette.StudioCommand> DefaultCommands => _defaultCommands;

    /// <summary>Takes the keymap from settings again, after Settings changed it.</summary>
    internal void ReloadKeys()
    {
        Commands = Keymaps.Keymap.Apply(_defaultCommands, Keymaps.Keymap.LoadPreset(), Keymaps.Keymap.LoadOwn());

        // macOS cannot swap the window's menu for a new one ("The menu being updated does not match"), so the
        // items it already has only get their new keys.
        foreach (var command in Commands)
        {
            if (_menuItems.TryGetValue((command.Category, command.Title), out var item))
            {
                item.Gesture = command.Shortcut?.Gesture;
            }
        }
    }

    private void FocusEditor()
    {
        if (IsNotebookOpen)
        {
            _notebook.Focus();
        }
        else
        {
            _editor.Focus();
        }
    }

    /// <summary>Puts # before the selected lines (or the caret's line), or takes it away when they all have it.</summary>
    private void ToggleComment()
    {
        if (IsNotebookOpen)
        {
            return;
        }

        var document = _editor.Document;
        int start = document.GetLineByOffset(_editor.SelectionLength > 0 ? _editor.SelectionStart : _editor.CaretOffset).LineNumber;
        int endOffset = _editor.SelectionLength > 0 ? _editor.SelectionStart + _editor.SelectionLength : _editor.CaretOffset;
        var endLine = document.GetLineByOffset(endOffset);
        // A selection that ends at the start of a line does not take that line in.
        int end = endLine.LineNumber > start && endOffset == endLine.Offset && _editor.SelectionLength > 0 ? endLine.LineNumber - 1 : endLine.LineNumber;
        var lines = Enumerable.Range(start, end - start + 1).Select(document.GetLineByNumber).ToList();
        var texts = lines.Select(l => document.GetText(l)).ToList();
        string newText = string.Join("\n", Sinew.Studio.Editor.Comments.Toggle(texts));
        int from = lines[0].Offset, to = lines[^1].EndOffset;
        document.Replace(from, to - from, newText);
        _editor.Select(from, newText.Length);
    }

    private void InsertPipe()
    {
        if (IsNotebookOpen)
        {
            return;
        }

        int at = _editor.SelectionLength > 0 ? _editor.SelectionStart : _editor.CaretOffset;
        _editor.Document.Replace(at, _editor.SelectionLength, " | ");
        _editor.CaretOffset = at + 3;
        _editor.Focus();
    }

    // A shortcut can reach Studio twice on macOS (the menu and the key event); one run is meant.
    private async Task RunLineOnceAsync()
    {
        if ((DateTime.UtcNow - _lastRun).TotalMilliseconds < 200)
        {
            return;
        }

        _lastRun = DateTime.UtcNow;
        if (RefusesToRun())
        {
            return;
        }

        await RunLineAsync();
    }

    /// <summary>Text files and Markdown are not run; the status bar says so.</summary>
    private bool RefusesToRun()
    {
        if (_active.Kind is FileKind.Sinew or FileKind.Notebook)
        {
            return false;
        }

        SetStatus($"Only Sinew scripts and notebooks run; {_active.Name} is not one");
        return true;
    }

    private async Task RunFileOnceAsync()
    {
        if ((DateTime.UtcNow - _lastRun).TotalMilliseconds < 200)
        {
            return;
        }

        _lastRun = DateTime.UtcNow;
        if (RefusesToRun())
        {
            return;
        }

        if (IsNotebookOpen)
        {
            await RunAllCellsAsync();
        }
        else
        {
            await RunFromEditorAsync(_editor.Text);
        }
    }

    /// <summary>Opens the palette on the project's files (Ctrl+P).</summary>
    internal void ShowFileChooser()
        => Palette.ShowFiles(Commands, _project ?? (_file is null ? _session.BaseDirectory : Path.GetDirectoryName(_file)!));

    /// <summary>Opens the palette on the commands (Ctrl+Shift+P).</summary>
    internal void ShowCommandPalette() => Palette.ShowCommands(Commands);

    private readonly Dictionary<(string Category, string Title), NativeMenuItem> _menuItems = new();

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

                _menuItems[(command.Category, command.Title)] = item;

                item.Click += async (_, _) => await command.Run();
                items.Items.Add(item);
            }

            menu.Items.Add(new NativeMenuItem(group.Key) { Menu = items });
        }

        return menu;
    }

    /// <summary>
    /// Builds the default layout: Files on the left, the editor over the Console in the middle, Environment and
    /// Agent over Plots and Reports on the right. Each pane remembers its home dock, so a pane whose floating window
    /// was closed goes back there.
    /// </summary>
    private RootDock BuildLayout()
    {
        var factory = _factory;
        _tools.Clear();
        Tool MakeTool(string id, string title, object content, string home)
        {
            var tool = new Tool { Id = id, Title = title, Content = content, CanClose = false };
            _tools[id] = (tool, home);
            return tool;
        }

        var editorDocument = _editorDocument = _active.Tab;
        var documents = _documents = new DocumentDock
        {
            Id = "Documents",
            Proportion = 0.62,
            CanCreateDocument = false,
            VisibleDockables = factory.CreateList<IDockable>([.. _openFiles.Select(f => f.Tab)]),
            ActiveDockable = editorDocument,
        };

        var consoleTool = MakeTool("Console", "Console", _console, "ConsoleDock");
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
            Proportion = 0.51,
            VisibleDockables = factory.CreateList<IDockable>(documents, new ProportionalDockSplitter(), consoleDock),
        };

        var projectTool = MakeTool("Project", "Files", _files, "ProjectDock");
        var gitTool = MakeTool("Git", "Git", _git, "ProjectDock");
        var packagesTool = MakeTool("Packages", "Packages", _packages, "ProjectDock");
        var tasksTool = MakeTool("Tasks", "Tasks", _tasks, "WorkDock");
        var testsTool = MakeTool("Tests", "Tests", _tests, "WorkDock");
        var snapshotsTool = MakeTool("Snapshots", "Snapshots", _snapshots, "WorkDock");
        var databasesTool = MakeTool("Databases", "Databases", _databases, "EnvironmentDock");

        // The left side: the project's files and what changes them (Git, Packages) on top, and what runs on
        // them (Tasks, Tests, Snapshots) below, so neither group hides behind a row of seven tabs.
        var projectDock = new ToolDock
        {
            Id = "ProjectDock",
            Alignment = Alignment.Left,
            Proportion = 0.6,
            VisibleDockables = factory.CreateList<IDockable>(projectTool, gitTool, packagesTool),
            ActiveDockable = projectTool,
        };
        var workDock = new ToolDock
        {
            Id = "WorkDock",
            Alignment = Alignment.Left,
            Proportion = 0.4,
            VisibleDockables = factory.CreateList<IDockable>(tasksTool, testsTool, snapshotsTool),
            ActiveDockable = tasksTool,
        };
        var left = new ProportionalDock
        {
            Id = "Left",
            Orientation = DockOrientation.Vertical,
            Proportion = 0.17,
            VisibleDockables = factory.CreateList<IDockable>(projectDock, new ProportionalDockSplitter(), workDock),
        };

        var environmentTool = MakeTool("Environment", "Environment", _environment, "EnvironmentDock");
        var agentTool = MakeTool("Agent", "Agent", _agent, "EnvironmentDock");
        var environmentDock = new ToolDock
        {
            Id = "EnvironmentDock",
            Alignment = Alignment.Right,
            Proportion = 0.4,
            VisibleDockables = factory.CreateList<IDockable>(environmentTool, databasesTool, agentTool),
            ActiveDockable = environmentTool,
        };

        var plotsTool = MakeTool("Plots", "Plots", _plots, "OutputDock");
        var reportsTool = MakeTool("Reports", "Reports", _reports, "OutputDock");
        var helpTool = MakeTool("Help", "Help", _help, "OutputDock");
        var liveTool = MakeTool("Live", "Live", _live, "OutputDock");
        var outputDock = new ToolDock
        {
            Id = "OutputDock",
            Alignment = Alignment.Right,
            Proportion = 0.6,
            VisibleDockables = factory.CreateList<IDockable>(plotsTool, reportsTool, liveTool, helpTool),
            ActiveDockable = plotsTool,
        };

        var right = new ProportionalDock
        {
            Id = "Right",
            Orientation = DockOrientation.Vertical,
            Proportion = 0.32,
            VisibleDockables = factory.CreateList<IDockable>(environmentDock, new ProportionalDockSplitter(), outputDock),
        };

        var main = new ProportionalDock
        {
            Id = "Main",
            Orientation = DockOrientation.Horizontal,
            VisibleDockables = factory.CreateList<IDockable>(
                left, new ProportionalDockSplitter(), center, new ProportionalDockSplitter(), right),
        };

        var root = new RootDock
        {
            Id = "Root",
            VisibleDockables = factory.CreateList<IDockable>(main),
            DefaultDockable = main,
            ActiveDockable = main,
        };

        _layout = root;
        return root;
    }

    /// <summary>The dock layout, for the smoke test.</summary>
    internal IDock Layout => _layout;

    private RootDock _layout = null!;

    /// <summary>Puts back any pane that is in neither the window nor a floating window, such as one whose floating window was closed.</summary>
    private void RestoreMissing()
    {
        foreach (var (tool, home) in _tools.Values)
        {
            if (!IsPlaced(tool))
            {
                Restore(tool, home);
            }
        }

        foreach (var open in _openFiles.Where(f => !IsPlaced(f.Tab)))
        {
            _factory.AddDockable(_documents, open.Tab);
        }

        if (!IsPlaced(_editorDocument) || _active.Host.Content is null)
        {
            _factory.SetActiveDockable(_active.Tab);
        }
    }

    private bool IsPlaced(IDockable dockable)
        => Contains(_layout, dockable) || (_layout.Windows?.Any(w => w.Layout is { } floating && Contains(floating, dockable)) ?? false);

    private static bool Contains(IDockable root, IDockable dockable)
        => ReferenceEquals(root, dockable) || (root is IDock { VisibleDockables: { } children } && children.Any(child => Contains(child, dockable)));

    private void Restore(Tool tool, string home)
    {
        var dock = FindDock(_layout, home) as IDock ?? AllDocks(_layout).OfType<ToolDock>().FirstOrDefault();
        if (dock is null)
        {
            return;
        }

        _factory.AddDockable(dock, tool);
        _factory.SetActiveDockable(tool);
    }

    private static IEnumerable<IDockable> AllDocks(IDockable root)
        => root is IDock { VisibleDockables: { } children } ? children.SelectMany(AllDocks).Prepend(root) : [root];

    /// <summary>Closes floating windows and puts every pane back where it started.</summary>
    internal void ResetLayout()
    {
        foreach (var window in _layout.Windows?.ToList() ?? [])
        {
            _factory.CloseWindow(window);
        }

        DockHost.Layout = null;
        // The panes' content must leave the old layout's controls before the new layout can show it.
        Dispatcher.UIThread.Post(() =>
        {
            var root = BuildLayout();
            _factory.InitLayout(root);
            DockHost.Layout = root;
            UpdateTitle();
            SetStatus("Layout reset");
        }, DispatcherPriority.Background);
    }

    /// <summary>The completion source the settings name, made once and again after the settings change.</summary>
    private (ICompletionProvider? Provider, CompletionSettings Settings) CompletionSource
        => _completionSource ??= MakeCompletionSource(CompletionSettings.Load());

    private (ICompletionProvider? Provider, CompletionSettings Settings) MakeCompletionSource(CompletionSettings settings)
    {
        if (settings.Problem(_agent.Session is not null) is not null)
        {
            return (null, settings);
        }

        ICompletionProvider? provider = settings.Source switch
        {
            Completion.CompletionSource.Claude => new ClaudeCompletionProvider(settings.EffectiveClaudeKey, settings.ClaudeModel),
            Completion.CompletionSource.OpenAiCompatible => new ServerCompletionProvider(settings.ServerUrl, settings.ServerModel.Trim(), settings.ServerKey),
            Completion.CompletionSource.Agent => new AgentCompletionProvider(() => Dispatcher.UIThread.InvokeAsync(async () =>
            {
                if (_agent.Session is null && Agents.AgentSettings.IsConfigured)
                {
                    await _agent.ConnectAsync(Agents.AgentSettings.LoadCommand());
                }

                return _agent.Session;
            })),
            _ => null,
        };
        return (provider, settings);
    }

    /// <summary>Uses new completion settings from now on.</summary>
    internal void CompletionSettingsChanged()
    {
        _inline.Clear();
        _completionSource = null;
    }

    internal InlineCompletion InlineCompletion => _inline;

    private async Task<string> CompletionNamesAsync()
    {
        try
        {
            var bindings = await _session.GetBindingsAsync();
            return string.Join('\n', bindings.Take(60).Select(b => b.Columns is { } columns
                ? $"{b.Name}: table ({string.Join(", ", columns.Select(c => $"{c.Name} {c.Type}"))})"
                : $"{b.Name}: {b.Type}"));
        }
        catch (InvalidOperationException)
        {
            return "";
        }
    }

    /// <summary>Floats a pane in a window of its own, for the smoke test.</summary>
    internal void FloatTool(string id) => _factory.FloatDockable(_tools[id].Tool);

    /// <summary>The floating windows, for the smoke test.</summary>
    internal IReadOnlyList<IDockWindow> FloatingWindows => _layout.Windows?.ToList() ?? [];

    internal void CloseFloatingWindow(IDockWindow window) => _factory.CloseWindow(window);

    /// <summary>Whether a pane is in the window (true) or a floating window (also true), not lost.</summary>
    internal bool IsToolPlaced(string id, out bool floating)
    {
        var tool = _tools[id].Tool;
        floating = !Contains(_layout, tool);
        return IsPlaced(tool);
    }

    /// <summary>Brings a pane to the front, wherever it is; a pane that was lost goes back to its home dock.</summary>
    internal void ShowTool(string id)
    {
        if (!_tools.TryGetValue(id, out var entry))
        {
            return;
        }

        if (!IsPlaced(entry.Tool))
        {
            Restore(entry.Tool, entry.Home);
        }

        if (entry.Tool.Owner is IDock owner)
        {
            owner.ActiveDockable = entry.Tool;
        }
    }


    internal TextEditor Editor => _editor;

    /// <summary>The agent's cursor in the editor, for the smoke test.</summary>
    internal AgentEdits AgentEdits => _agentEdits;

    internal SessionHost Session => _session;

    internal ConsoleView ConsolePane => _console;

    internal PlotsView PlotsPane => _plots;

    internal ReportsView ReportsPane => _reports;

    /// <summary>
    /// The folder relative file names in a run are read from: the folder of the file in front (also for the console),
    /// else the project folder, else the folder the session started in.
    /// </summary>
    internal string? RunFolder => _active.Path is { } path ? Path.GetDirectoryName(path) : _project;

    /// <summary>
    /// Runs code from the file in front. When that file is in another project of the open folder than the session's
    /// (another member of the open solution), the session moves to that project first, so the project's settings,
    /// with the solution's under them, apply as they do with sinew run.
    /// </summary>
    internal async Task<RunOutcome> RunFromEditorAsync(string code)
    {
        if (_active.Path is { } path && _project is { } open && Inside(path, open) && Path.GetDirectoryName(path) is { } folder
            && !SameProject(Projects.SinewProject.ProjectFolderOf(folder), _session.ProjectDirectory))
        {
            await UseProjectAsync(folder);
        }

        return await RunAsync(code);
    }

    private static bool SameProject(string? a, string? b) => a is null || b is null ? a == b : SamePath(a, b);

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
            outcome = await _session.RunAsync(code, cancellationToken: cancel.Token, baseDirectory: RunFolder);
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
            ShowTool("Plots");
        }

        // The run's own report or styled table wins over one it showed on the way; a chart's page does not.
        if (outcome.ShownPage is not null && (outcome.Html is null || outcome.Png is not null))
        {
            ShowReportsPane();
            _reports.Show(outcome.ShownPage);
        }
        else if (outcome.Html is not null)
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

    /// <summary>Opens the whole value bound to <paramref name="name"/> as text in a tab next to the editor.</summary>
    internal async Task<ValueView?> ViewValueAsync(string name)
    {
        string? text = await _session.GetTextAsync(name);
        if (text is null)
        {
            SetStatus($"{name} is not bound");
            return null;
        }

        return ShowText(name, _environment.Bindings.FirstOrDefault(b => b.Name == name)?.Type ?? "value", text);
    }

    /// <summary>Shows text to read in a tab of its own, or in the tab that has this name already.</summary>
    private ValueView ShowText(string name, string type, string text)
    {
        if (!_valueViews.TryGetValue(name, out var open) || !(_documents.VisibleDockables?.Contains(open.Document) ?? false))
        {
            var view = new ValueView();
            var document = new Document { Id = "Value:" + name, Title = name, Content = view, CanClose = true };
            open = (document, view);
            _valueViews[name] = open;
            _factory.AddDockable(_documents, document);
        }

        open.View.Show(name, type, text);
        _factory.SetActiveDockable(open.Document);
        _factory.SetFocusedDockable(_documents, open.Document);
        return open.View;
    }

    /// <summary>Removes values from the session, and closes their data and value tabs.</summary>
    internal async Task RemoveValuesAsync(IReadOnlyList<string> names)
    {
        var removed = await _session.RemoveAsync(names);
        CloseValueTabs(removed);
        await RefreshEnvironmentAsync();
        SetStatus(removed.Count switch
        {
            0 => "Nothing was removed",
            1 => $"Removed {removed[0]}",
            _ => $"Removed {removed.Count} values",
        });
    }

    /// <summary>Removes every value from the session, after asking when <paramref name="confirm"/> is set.</summary>
    internal async Task ClearEnvironmentAsync(bool confirm)
    {
        int count = _environment.Bindings.Count;
        if (count == 0)
        {
            SetStatus("The environment is already empty");
            return;
        }

        if (confirm)
        {
            string? answer = await Dialogs.ChooseAsync(this, "Clear the environment",
                $"Remove all {count} values from the session? Tables, values and functions you bound will be gone; files on disk are not touched.",
                "Remove all", "Cancel");
            if (answer != "Remove all")
            {
                return;
            }
        }

        var names = _environment.Bindings.Select(b => b.Name).ToList();
        await _session.ClearAsync();
        CloseValueTabs(names);
        await RefreshEnvironmentAsync();
        SetStatus($"Removed all {count} values");
    }

    private void CloseValueTabs(IEnumerable<string> names)
    {
        foreach (string name in names)
        {
            if (_dataViews.Remove(name, out var data))
            {
                _factory.CloseDockable(data.Document);
            }

            if (_valueViews.Remove(name, out var value))
            {
                _factory.CloseDockable(value.Document);
            }
        }
    }

    private static readonly FilePickerFileType DataFiles = new("Data files")
    {
        Patterns = ["*.csv", "*.tsv", "*.txt", "*.xlsx", "*.json", "*.ndjson", "*.jsonl", "*.parquet", "*.arrow", "*.feather"],
    };

    /// <summary>
    /// Reads a data file into a new table, as RStudio's Import Dataset does: asks for the file (unless given) and the
    /// table's name, then runs the read line in the console, so it can be copied into a script, and opens the rows.
    /// </summary>
    internal async Task ImportDataAsync(string? path = null, string? name = null)
    {
        if (path is null)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import a data file",
                AllowMultiple = false,
                FileTypeFilter = [DataFiles, FilePickerFileTypes.All],
            });
            if (files is not [var picked] || picked.TryGetLocalPath() is not { } local)
            {
                return;
            }

            path = local;
        }

        if (ImportCode.ReaderFor(path) is null)
        {
            SetStatus($"Sinew cannot read {Path.GetFileName(path)}: use a CSV, Excel, JSON, Parquet or Arrow file");
            return;
        }

        name ??= await Dialogs.AskTextAsync(this, "Import a data file", $"Name for the table read from {Path.GetFileName(path)}:", ImportCode.NameFor(path), "Import");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        name = name.Trim();
        if (!ImportCode.IsName(name))
        {
            SetStatus($"{name} is not a name Sinew can bind: use letters, digits and _, starting with a letter");
            return;
        }

        var outcome = await RunAsync(ImportCode.For(name, path, RunFolder ?? _session.BaseDirectory));
        if (outcome.Success)
        {
            await ViewTableAsync(name);
        }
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
        ShowTool("Agent");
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
        => Dispatcher.UIThread.Invoke(() => _openFiles.FirstOrDefault(f => SamePath(path, f.Path)) is { } open ? TextOf(open) : null);

    /// <summary>A file's text as its tab has it, unsaved changes included.</summary>
    private string TextOf(OpenFile open)
        => open == _active
            ? (IsNotebookOpen ? _notebook.Text : _editor.Text)
            : (open.Kind == FileKind.Notebook ? open.NotebookText ?? "" : open.Text.Text);

    Task<bool> Agents.IAgentHost.WriteOpenFileAsync(string path, string content)
        => Dispatcher.UIThread.InvokeAsync(() => WriteForAgentAsync(path, content));

    /// <summary>Whether the person typed in the last few seconds; the agent's edits then do not switch tabs.</summary>
    private bool PersonIsTyping => DateTime.UtcNow - _lastTyped < TimeSpan.FromSeconds(3);

    private DateTime _lastTyped;

    /// <summary>
    /// Shows a file the agent writes in the editor, as the agent's cursor types it in. An open file changes in its
    /// tab, unsaved, so it can be read, undone or saved; its tab comes to the front unless the person is typing. Any
    /// other file is written on disk and then opened in a tab, with the change shown the same way.
    /// </summary>
    internal async Task<bool> WriteForAgentAsync(string path, string content)
    {
        var open = _openFiles.FirstOrDefault(f => SamePath(path, f.Path));
        if (open is null)
        {
            string old = File.Exists(path) ? await File.ReadAllTextAsync(path) : "";
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, content);
            if (!PersonIsTyping && OpenFile.LooksLikeText(path))
            {
                await OpenFileAsync(path);
                if (SamePath(path, _active.Path) && !IsNotebookOpen)
                {
                    var (start, _, inserted) = AgentEdits.Diff(old, content);
                    _agentEdits.Show(start, inserted.Length);
                    SetStatus($"The agent wrote {Path.GetFileName(path)}");
                }
            }

            return true;
        }

        if (open != _active && !PersonIsTyping)
        {
            await ActivateAsync(open);
        }

        if (open == _active)
        {
            return SetEditorText(content, "The agent") is null;
        }

        // The person is typing in another tab: the change goes into this file's tab without bringing it forward.
        if (open.Kind == FileKind.Notebook)
        {
            open.NotebookText = content;
        }
        else
        {
            _agentEdits.Apply(open.Text, content);
        }

        open.Dirty = true;
        open.Tab.Title = open.Name + " •";
        SetStatus($"The agent edited {open.Name} in its tab; save to keep it");
        return true;
    }

    Task<RunOutcome> Agents.IStudioTools.RunInConsoleAsync(string code) => Dispatcher.UIThread.InvokeAsync(() => RunAsync(code));

    SessionHost Agents.IStudioTools.Session => _session;

    Task<Agents.StudioEditorState> Agents.IStudioTools.GetEditorAsync() => Dispatcher.UIThread.InvokeAsync(EditorState).GetTask();

    Task<string?> Agents.IStudioTools.SetEditorTextAsync(string text) => Dispatcher.UIThread.InvokeAsync<string?>(() => SetEditorText(text, "The agent")).GetTask();

    Task<Agents.StudioWindowState> Agents.IStudioTools.GetWindowStateAsync() => Dispatcher.UIThread.InvokeAsync(() =>
    {
        IEnumerable<Agents.StudioProblem> problems = IsNotebookOpen
            ? _notebook.ProblemsInFile().Select(p => new Agents.StudioProblem(p.Line, p.Column, p.IsError, p.Message))
            : _language.Diagnostics.Select(d =>
            {
                var at = _editor.Document.GetLocation(Math.Min(d.Start, _editor.Document.TextLength));
                return new Agents.StudioProblem(at.Line, at.Column, d.IsError, d.Message);
            });
        return new Agents.StudioWindowState(EditorState(), _project, _console.Transcript, problems.ToList(), _plots.CurrentPng, _plots.Count, StatusText.Text ?? "");
    }).GetTask();

    /// <summary>The open file as the person sees it, for the agent.</summary>
    internal Agents.StudioEditorState EditorState()
    {
        string name = _file is null ? (IsNotebookOpen ? "untitled.snwnb" : "untitled.snw") : Path.GetFileName(_file);
        var caret = _editor.TextArea.Caret;
        return IsNotebookOpen
            ? new Agents.StudioEditorState(_file, name, _notebook.Text, true, _dirty, 1, 1, "")
            : new Agents.StudioEditorState(_file, name, _editor.Text, false, _dirty, caret.Line, caret.Column, _editor.SelectedText ?? "");
    }

    /// <summary>Replaces the open file's text in the editor, unsaved; Ctrl+Z undoes it in a script.</summary>
    internal string? SetEditorText(string content, string who)
    {
        if (IsNotebookOpen)
        {
            try
            {
                _notebook.Load(content);
            }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException)
            {
                return "the notebook text could not be read: " + ex.Message;
            }

            _ = _language.NotebookChangedAsync();
        }
        else
        {
            _agentEdits.Apply(_editor.Document, content);
        }

        MarkDirty();
        SetStatus($"{who} edited {(_file is null ? "the file" : Path.GetFileName(_file))}; save to keep it");
        return null;
    }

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

    internal TasksView TasksPane => _tasks;

    internal TestsView TestsPane => _tests;

    internal SnapshotsView SnapshotsPane => _snapshots;

    internal DatabasesView DatabasesPane => _databases;

    internal LiveView LivePane => _live;

    internal GitView GitPane => _git;

    internal PackagesView PackagesPane => _packages;

    /// <summary>Asks whether a plugin may be installed: it runs its own program on this computer.</summary>
    private async Task<bool> AllowPluginAsync(Projects.PluginQuestion plugin)
    {
        string text = $"{plugin.Name} {plugin.Version} is a plugin: it runs its own program on this computer, with your permissions."
            + (plugin.Description is { Length: > 0 } description ? $"\n\n{description}" : "")
            + (plugin.From is { Length: > 0 } from ? $"\n\nFrom {from}" : "")
            + "\n\nAllow it only if you trust where it comes from.";
        return await Dialogs.ChooseAsync(this, "Allow a plugin?", text, "Don't allow", "Allow") == "Allow";
    }

    /// <summary>
    /// Runs code from the Databases pane in the console. When the session does not know a database yet (it was added
    /// to sinew.toml after the session started), the session starts afresh in the project and the code runs again.
    /// </summary>
    private async Task<bool> RunDatabaseCodeAsync(string code)
    {
        var outcome = await RunAsync(code);
        if (outcome.Error?.Contains("unknown database", StringComparison.Ordinal) == true && _project is { } project)
        {
            await ReloadSessionAsync(project, "the project's databases changed");
            outcome = await RunAsync(code);
        }

        return outcome.Success;
    }

    /// <summary>Starts the console session afresh in <paramref name="project"/>, so its sinew.toml applies again.</summary>
    internal async Task ReloadSessionAsync(string project, string why)
    {
        try
        {
            await _session.ReloadProjectAsync(project);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or FormatException)
        {
            SetStatus($"Could not start a new session in {project}: {ex.Message}");
            return;
        }

        CloseValueTabs(_dataViews.Keys.Concat(_valueViews.Keys).ToList());
        await RefreshEnvironmentAsync();
        _console.WriteOutput($"(new session: {why})\n");
    }

    /// <summary>Puts <paramref name="line"/> into the file in front, on a line of its own after the caret's line.</summary>
    private void InsertLine(string line)
    {
        var document = _editor.Document;
        var at = document.GetLineByOffset(_editor.CaretOffset);
        string text = at.Length == 0 ? line : "\n" + line;
        int offset = at.Length == 0 ? at.Offset : at.EndOffset;
        document.Insert(offset, text);
        _editor.CaretOffset = offset + text.Length;
        _editor.Focus();
    }

    /// <summary>Shows the project folder in the Files, Tasks and Tests panes.</summary>
    private void ShowProject()
    {
        _files.Show(_project);
        var project = Projects.SinewProject.Load(_project);
        _tasks.Show(project);
        _tests.Show(project);
        _snapshots.Show(_project);
        _databases.Show(_project);
        _git.Show(_project);
        _packages.Show(_project);
        ShowProjectName();
    }

    /// <summary>Makes <paramref name="folder"/> the project: the Files pane lists it, and the agent may change files in it.</summary>
    internal void OpenFolder(string folder)
    {
        _project = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        RememberFolder(_project);
        ShowProject();
        Watch();
        SetStatus($"Opened the folder {_project}" + (_agent.Session is null ? "" : "; reconnect the agent to work there"));
        _projectSwitch = UseProjectAsync(_project);
    }

    /// <summary>The move of the session to the project of the folder just opened, for the smoke test.</summary>
    internal Task ProjectSwitch => _projectSwitch;

    private Task _projectSwitch = Task.CompletedTask;

    /// <summary>
    /// Moves the console session to the project of <paramref name="folder"/>, so project_dir(), solution_dir() and the
    /// project's settings, secrets and packages apply. Another project means a fresh session, as in RStudio.
    /// </summary>
    private async Task UseProjectAsync(string folder)
    {
        try
        {
            if (!await _session.UseProjectAsync(folder))
            {
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or FormatException)
        {
            SetStatus($"Could not use the project in {folder}: {ex.Message}");
            return;
        }

        CloseValueTabs(_dataViews.Keys.Concat(_valueViews.Keys).ToList());
        await RefreshEnvironmentAsync();
        string where = _session.ProjectDirectory is { } project ? $"the project {Path.GetFileName(project)}" : folder;
        _console.WriteOutput($"(new session for {where})\n");
        ShowProjectName();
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
            ShowProject();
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
        var outcome = await RunFromEditorAsync(cell.Source);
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
    /// shows the page in the Reports pane. Another <paramref name="extension"/>, such as .pdf or .docx, is written by a
    /// plugin of the project (documents) and opens where it is best seen.
    /// </summary>
    internal async Task<string?> RenderNotebookAsync(string extension = ".html")
    {
        if (!IsNotebookOpen)
        {
            SetStatus("Open a notebook (.snwnb) to render it");
            return null;
        }

        if (_file is null)
        {
            await SaveAsync(saveAs: true);
            if (_file is null)
            {
                return null;
            }
        }

        string target = Path.ChangeExtension(_file, extension);
        DateTime? before = File.Exists(target) ? File.GetLastWriteTimeUtc(target) : null;
        SetStatus("Rendering the notebook…");
        var errors = await SessionHost.RenderNotebookAsync(_notebook.Text, _file, target);
        if (!File.Exists(target) || File.GetLastWriteTimeUtc(target) == before)
        {
            // The last error says why nothing was saved; those before it are of cells.
            string why = errors.Count == 0 ? "nothing was saved" : errors[^1].Message + (errors[^1].Hint is { } hint ? $"; {hint}" : "");
            SetStatus("Could not render the notebook: " + why);
            return null;
        }

        await OpenSavedAsync(target);
        SetStatus(errors.Count == 0 ? $"Saved {target}" : $"Saved {target}; {Plural(errors.Count, "cell")} failed");
        return target;
    }

    /// <summary>Brings the Reports pane to the front, so its web view is created.</summary>
    internal void ShowReportsPane()
    {
        ShowTool("Reports");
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

        await RunFromEditorAsync(code);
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

    /// <summary>Where Studio looks for new versions; the smoke test points it at a server of its own.</summary>
    internal Updates.Updater Updater { get; set; } = Updates.Updater.Default;

    /// <summary>How this Studio is installed, which decides how it updates; the smoke test pretends.</summary>
    internal Updates.Installation UpdateInstallation { get; set; } = Updates.Installation.Current;

    /// <summary>Replaces running the installer and closing Studio; the smoke test only downloads and checks.</summary>
    internal Action<string>? InstallerOverride { get; set; }

    /// <summary>The update popup on show, if any.</summary>
    internal UpdateDialog? UpdatePopup { get; private set; }

    /// <summary>
    /// Looks for a newer Studio. An automatic check runs only when switched on, at most once a day, never for a build from
    /// source, and stays quiet when there is nothing new, the version was ignored, or GitHub cannot be reached. A check
    /// from the command palette or Settings always says what it found.
    /// </summary>
    internal async Task<Updates.StudioRelease?> CheckForUpdatesAsync(bool automatic, Version? current = null)
    {
        current ??= Updates.Updater.Current;
        var settings = Updates.UpdateSettings.Load();
        if (automatic && (!settings.CheckDue(DateTimeOffset.UtcNow) || current.Major == 0))
        {
            return null;
        }

        if (!automatic)
        {
            SetStatus("Looking for a new version…");
        }

        Updates.StudioRelease? release;
        try
        {
            release = await Updater.CheckAsync(current, settings.PreReleases);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        {
            if (!automatic)
            {
                SetStatus($"Could not look for a new version: {ex.Message}");
            }

            return null;
        }

        (settings with { LastCheck = DateTimeOffset.UtcNow }).Save();
        if (release is null)
        {
            if (!automatic)
            {
                SetStatus(current.Major == 0 ? "No release found newer than this build" : $"Sinew Studio {current} is the newest version");
            }

            return null;
        }

        if (automatic && settings.Ignored == release.Number)
        {
            return null;
        }

        SetStatus($"Sinew Studio {release.Number} is out");
        ShowUpdate(release, current);
        return release;
    }

    private void ShowUpdate(Updates.StudioRelease release, Version current)
    {
        UpdatePopup?.Close();
        var popup = UpdatePopup = new UpdateDialog(release, current, UpdateInstallation, Updater);
        if (InstallerOverride is { } install)
        {
            popup.StartInstaller = install;
        }
        else
        {
            popup.InstallStarted += Close;
        }

        popup.Closed += (_, _) =>
        {
            if (UpdatePopup == popup)
            {
                UpdatePopup = null;
            }

            if (popup.Choice == UpdateChoice.Disable)
            {
                SetStatus("Automatic update checks are off; Settings, Updates turns them on");
            }
            else if (popup.Choice == UpdateChoice.Ignore)
            {
                SetStatus($"Studio will not offer {release.Number} again");
            }
        };
        _ = popup.ShowDialog(this);
    }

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
        settings.CompletionChanged += CompletionSettingsChanged;
        settings.CheckForUpdates = () => CheckForUpdatesAsync(automatic: false);
        settings.DefaultCommands = () => _defaultCommands;
        settings.KeysChanged += ReloadKeys;
        settings.ShowSection(section);
        settings.TryCompletion = async chosen =>
        {
            var (provider, _) = MakeCompletionSource(chosen);
            if (provider is null)
            {
                return "";
            }

            var example = new CompletionRequest("example.snw", "sales = read csv \"sales.csv\"\ntotals = sales | group by region | summarize total = ", "", "");
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            return await Task.Run(() => provider.CompleteAsync(example, cancel.Token));
        };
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
