using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Sinew.Studio.Projects;

namespace Sinew.Studio.Views;

/// <summary>
/// The Tasks pane: the open project's entry and the tasks from its sinew.toml, each with a Run button. A task runs
/// <c>sinew task</c> in the project folder; its output shows below, and Stop ends it.
/// </summary>
internal sealed class TasksView : DockPanel
{
    private static readonly FontFamily Mono = new("Cascadia Code, Consolas, Menlo, DejaVu Sans Mono, monospace");

    private readonly TextBlock _title = new() { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _list = new() { Spacing = 2, Margin = new Thickness(6, 0, 6, 4) };
    private readonly TextBox _output;
    private readonly TextBlock _status = new() { Classes = { "hint" }, Margin = new Thickness(8, 2), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _stop;
    private readonly Control _empty;
    private readonly Grid _body;
    private readonly List<string> _lines = [];
    private CancellationTokenSource? _running;

    public TasksView()
    {
        var header = new DockPanel { Margin = new Thickness(8, 6, 4, 4) };
        _stop = Ui.Flat("Stop", "Stop the running task");
        _stop.IsEnabled = false;
        _stop.Click += (_, _) => Stop();
        SetDock(_stop, Avalonia.Controls.Dock.Right);
        header.Children.Add(_stop);
        var manage = Ui.Flat("Manage ▾", "New projects and solutions, solution members, packages and settings");
        // A flyout, so a click opens it under the button; it is filled as it opens, to fit the folder open now.
        var manageMenu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        // Filled before it opens: items added while a menu opens are not shown, which left an empty, 1 px wide menu.
        manage.Click += (_, _) =>
        {
            Ui.Fill(manageMenu, ManageItems?.Invoke() ?? []);
            manageMenu.ShowAt(manage);
        };
        ManageFlyout = manageMenu;
        ManageButton = manage;
        SetDock(manage, Avalonia.Controls.Dock.Right);
        header.Children.Add(manage);
        header.Children.Add(_title);
        SetDock(header, Avalonia.Controls.Dock.Top);
        Children.Add(header);

        _output = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = Mono,
            FontSize = 12,
            BorderThickness = new Thickness(0),
            Margin = new Thickness(4, 0, 4, 4),
        };
        SetDock(_status, Avalonia.Controls.Dock.Bottom);
        Children.Add(_status);

        _body = new Grid { RowDefinitions = new RowDefinitions("Auto,4,*") };
        var list = new ScrollViewer { Content = _list, MaxHeight = 260 };
        Grid.SetRow(list, 0);
        Grid.SetRow(_output, 2);
        _body.Children.Add(list);
        _body.Children.Add(_output);
        _empty = Ui.EmptyState("No project", "Open a folder with a sinew.toml to see its tasks here.");
        Children.Add(new Panel { Children = { _empty, _body } });
        Show(null);
    }

    /// <summary>The project on show, or null.</summary>
    public SinewProject? Project { get; private set; }

    /// <summary>What the last run printed so far.</summary>
    public string Output
    {
        get
        {
            lock (_lines)
            {
                return string.Join("\n", _lines);
            }
        }
    }

    /// <summary>True while a task runs.</summary>
    public bool Running => _running is not null;

    /// <summary>The exit code of the last run that finished, or null.</summary>
    public int? LastExitCode { get; private set; }

    /// <summary>The Manage button and its menu, for the smoke test.</summary>
    internal MenuFlyout ManageFlyout { get; private set; }

    internal Button ManageButton { get; private set; }

    /// <summary>The items of the Manage menu, from the window.</summary>
    public Func<MenuItem?[]>? ManageItems { get; set; }

    /// <summary>Raised with a solution member's folder when the person opens it.</summary>
    public event Action<string>? MemberOpened;

    /// <summary>Raised when the person asks to edit the tasks in the project settings.</summary>
    public event Action? EditTasksRequested;

    /// <summary>Raised with a task's name when the person asks to remove it.</summary>
    public event Action<string>? RemoveTaskRequested;

    /// <summary>Raised when the person asks to add a task.</summary>
    public event Action? AddTaskRequested;

    /// <summary>Raised when a run starts, so the window can bring the pane forward.</summary>
    public event Action? RunStarted;

    /// <summary>Shows <paramref name="project"/>'s entry and tasks, or the empty state when it is null.</summary>
    public void Show(SinewProject? project)
    {
        Project = project;
        _list.Children.Clear();
        _empty.IsVisible = project is null;
        _body.IsVisible = project is not null;
        _title.Text = project is null ? "Tasks" : project.IsSolution ? $"Solution {project.Name}" : $"Project {project.Name}";
        ToolTip.SetTip(_title, project?.Folder);
        if (project is null)
        {
            return;
        }

        if (project.Entry is { } entry && !project.IsSolution)
        {
            _list.Children.Add(Row("Run the project", $"sinew run ({entry})", () => RunAsync(["run"], "Run the project")));
        }

        _list.Children.Add(Row("Check", "sinew check", () => RunAsync(["check"], "Check")));
        if (project.IsSolution)
        {
            _list.Children.Add(new TextBlock
            {
                Text = project.Members.Count == 0 ? "No projects in this solution yet: Manage, New project in this solution." : "Projects in this solution",
                TextWrapping = TextWrapping.Wrap,
                Classes = { "hint" },
                Margin = new Thickness(4, 8, 4, 2),
            });
            foreach (string member in project.Members)
            {
                string folder = Path.GetFullPath(Path.Combine(project.Folder, member));
                var open = Ui.Small("Open", $"Open {member}'s entry file");
                open.Click += (_, _) => MemberOpened?.Invoke(folder);
                var row = new DockPanel { Margin = new Thickness(0, 1) };
                SetDock(open, Avalonia.Controls.Dock.Right);
                row.Children.Add(open);
                row.Children.Add(new TextBlock
                {
                    Text = member + (Directory.Exists(folder) ? "" : "  (missing)"),
                    FontWeight = FontWeight.Medium,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                ToolTip.SetTip(row, folder);
                _list.Children.Add(row);
            }
        }
        foreach (var task in project.Tasks)
        {
            _list.Children.Add(Row(task.Name, task.Command, () => RunTaskAsync(task.Name),
                Ui.Item("Edit the tasks…", () => EditTasksRequested?.Invoke()),
                Ui.Item($"Remove {task.Name}", () => RemoveTaskRequested?.Invoke(task.Name))));
        }

        if (project.Tasks.Count == 0)
        {
            _list.Children.Add(new TextBlock
            {
                Text = "No tasks yet. A task is a name and sinew commands, such as  ci = \"check && test\".",
                TextWrapping = TextWrapping.Wrap,
                Classes = { "hint" },
                Margin = new Thickness(4, 6),
            });
        }

        if (File.Exists(Path.Combine(project.Folder, SinewProject.FileName)))
        {
            var add = Ui.Flat("+ Add a task", "Add a task to [tasks] in sinew.toml");
            add.HorizontalAlignment = HorizontalAlignment.Left;
            add.Click += (_, _) => AddTaskRequested?.Invoke();
            _list.Children.Add(add);
        }
    }

    /// <summary>Runs the task called <paramref name="name"/>; returns sinew's exit code (-1 when it could not start).</summary>
    public Task<int> RunTaskAsync(string name) => RunAsync(["task", name], $"Task {name}");

    /// <summary>Runs sinew with <paramref name="arguments"/> in the project folder (or <paramref name="folder"/>), showing its output.</summary>
    public async Task<int> RunAsync(IReadOnlyList<string> arguments, string title, string? folder = null)
    {
        folder ??= Project?.Folder;
        if (folder is null)
        {
            return -1;
        }

        Stop();
        var cancel = _running = new CancellationTokenSource();
        lock (_lines)
        {
            _lines.Clear();
            _lines.Add("> sinew " + string.Join(' ', arguments.Select(a => a.Contains(' ', StringComparison.Ordinal) ? $"\"{a}\"" : a)));
        }

        _output.Text = Output;
        _stop.IsEnabled = true;
        _status.Text = $"{title}: running…";
        LastExitCode = null;
        RunStarted?.Invoke();
        int code;
        try
        {
            code = await SinewRunner.RunAsync(arguments, folder, Append, cancel.Token);
            _status.Text = code == 0 ? $"{title}: done" : $"{title}: failed (exit code {code})";
        }
        catch (OperationCanceledException)
        {
            code = -1;
            _status.Text = $"{title}: stopped";
        }
        catch (Exception ex) when (ex is FileNotFoundException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            code = -1;
            Append(ex.Message);
            _status.Text = $"{title}: could not start";
        }
        finally
        {
            if (ReferenceEquals(_running, cancel))
            {
                _running = null;
                _stop.IsEnabled = false;
            }

            cancel.Dispose();
        }

        LastExitCode = code;
        _output.Text = Output;
        _output.CaretIndex = _output.Text?.Length ?? 0;
        return code;
    }

    /// <summary>Stops the running task, if any.</summary>
    public void Stop()
    {
        try
        {
            _running?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It just finished.
        }
    }

    private void Append(string line)
    {
        lock (_lines)
        {
            _lines.Add(line);
        }

        Dispatcher.UIThread.Post(() =>
        {
            _output.Text = Output;
            _output.CaretIndex = _output.Text?.Length ?? 0;
        });
    }

    private static Control Row(string name, string command, Func<Task> run, params MenuItem?[] more)
    {
        var button = Ui.Small("Run", $"Run {name}");
        button.Click += async (_, _) => await run();
        var row = new DockPanel { Margin = new Thickness(0, 1) };
        SetDock(button, Avalonia.Controls.Dock.Right);
        row.Children.Add(button);
        row.Children.Add(new StackPanel
        {
            Spacing = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = name, FontWeight = FontWeight.Medium },
                new TextBlock { Text = command, FontFamily = Mono, FontSize = 11, Classes = { "hint" }, TextTrimming = TextTrimming.CharacterEllipsis },
            },
        });
        ToolTip.SetTip(row, command);
        MenuItem?[] items =
        [
            Ui.Item($"Run {name}", () => _ = run()),
            Ui.Item("Copy the command", () => _ = TopLevel.GetTopLevel(row)?.Clipboard is { } clipboard
                ? Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, command)
                : Task.CompletedTask),
            null,
            .. more,
        ];
        row.ContextMenu = Ui.Menu(items);
        return row;
    }
}
