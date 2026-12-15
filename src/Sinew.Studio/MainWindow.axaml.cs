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
using Sinew.Studio.Session;
using Sinew.Studio.Views;
using TextMateSharp.Grammars;
using DockOrientation = Dock.Model.Core.Orientation;

namespace Sinew.Studio;

/// <summary>
/// The Studio window: RStudio's four panes (editor, console, environment, plots) and a project
/// sidebar, as movable Dock panes.
/// </summary>
public sealed partial class MainWindow : Window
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
    private readonly Tool _plotsTool;
    private readonly Tool _reportsTool;
    private readonly ToolDock _outputDock;
    private readonly Document _editorDocument;
    private readonly LanguageFeatures _language;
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
        _session = new SessionHost(file is null ? null : Path.GetDirectoryName(file));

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
        _editor.Document.TextChanged += (_, _) =>
        {
            if (!_dirty)
            {
                _dirty = true;
                UpdateTitle();
            }
        };
        _language = new LanguageFeatures(_editor, DocumentUri(file));
        _language.DiagnosticsChanged += () => SetStatus(_status);

        _console = new ConsoleView();
        _console.Submitted += async (_, code) => await RunAsync(code);
        _session.OutputWritten += _console.WriteOutput;
        _plots = new PlotsView();
        _reports = new ReportsView();

        var factory = new Factory();
        var editorDocument = _editorDocument = new Document
        {
            Id = "Editor",
            Title = file is null ? "untitled.snw" : Path.GetFileName(file),
            Content = _editor,
            CanClose = false,
        };
        var documents = new DocumentDock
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

        var environmentTool = new Tool
        {
            Id = "Environment",
            Title = "Environment",
            Content = Placeholder("Bindings with their types and units come in a later phase."),
        };
        var environmentDock = new ToolDock
        {
            Id = "EnvironmentDock",
            Alignment = Alignment.Right,
            Proportion = 0.4,
            VisibleDockables = factory.CreateList<IDockable>(environmentTool),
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

        factory.InitLayout(root);
        DockHost.Factory = factory;
        DockHost.Layout = root;
        Layout = root;

        RunLineButton.Click += async (_, _) => await RunLineAsync();
        RunFileButton.Click += async (_, _) => await RunAsync(_editor.Text);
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
            _session.Dispose();
            await _language.DisposeAsync();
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
        string name = _file is null ? "untitled.snw" : Path.GetFileName(_file);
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
        _editor.Text = await File.ReadAllTextAsync(_file);
        _editor.CaretOffset = 0;
        _dirty = false;
        UpdateTitle();
        await _language.ReopenAsync(DocumentUri(_file));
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
                SuggestedFileName = _file is null ? "untitled.snw" : Path.GetFileName(_file),
                DefaultExtension = "snw",
                FileTypeChoices = [SinewFiles],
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
        Patterns = ["*.snw"],
        MimeTypes = ["text/plain"],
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
            _reports.Show(outcome.Html);
        }

        SetStatus(outcome.Cancelled ? "Stopped" : outcome.Success ? "Ready" : "The last run stopped with an error");
        return outcome;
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
        string problems = _language.IsConnected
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
