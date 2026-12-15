using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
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

    // The parameterless constructor is for the Avalonia previewer.
    public MainWindow()
        : this(new StartOptions())
    {
    }

    internal MainWindow(StartOptions options)
    {
        InitializeComponent();

        string? file = options.File is null ? null : Path.GetFullPath(options.File);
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

        _console = new ConsoleView();
        _console.Submitted += async (_, code) => await RunAsync(code);
        _plots = new PlotsView();
        _reports = new ReportsView();

        var factory = new Factory();
        var editorDocument = new Document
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
        SetStatus("Ready");
        Closed += (_, _) =>
        {
            _textMate.Dispose();
            _session.Dispose();
        };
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
        SetStatus("Running…");
        RunOutcome outcome = await _session.RunAsync(code);
        _console.Append(outcome);
        if (outcome.Png is not null)
        {
            _plots.Show(outcome.Png);
            _outputDock.ActiveDockable = _plotsTool;
        }

        if (outcome.Html is not null)
        {
            _reports.Show(outcome.Html);
        }

        SetStatus(outcome.Success ? "Ready" : "The last run stopped with an error");
        return outcome;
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
        => StatusText.Text = $"{text}  ·  Sinew Studio {StudioInfo.Version}  ·  Sinew engine {StudioInfo.EngineVersion}";

    private static TextBlock Placeholder(string text) => new()
    {
        Text = text,
        Margin = new Avalonia.Thickness(12),
        TextWrapping = TextWrapping.Wrap,
        Opacity = 0.7,
    };
}
