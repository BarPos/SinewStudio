using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Sinew.Studio.Projects;

namespace Sinew.Studio.Views;

/// <summary>
/// The Tests pane: the .snw and .snwnb files under the project's tests folder, run with <c>sinew test</c>. Each shows
/// whether it passed; a failed one shows why. Double click opens a test; Update writes its golden .out file.
/// </summary>
internal sealed class TestsView : DockPanel
{
    private static readonly FontFamily Mono = new("Cascadia Code, Consolas, Menlo, DejaVu Sans Mono, monospace");

    private readonly ListBox _list = new() { Margin = new Thickness(2, 0), SelectionMode = SelectionMode.Single };
    private readonly TextBox _details;
    private readonly TextBlock _summary = new() { Classes = { "hint" }, Margin = new Thickness(8, 2), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _runAll, _runOne, _update, _stop;
    private readonly Control _empty;
    private readonly Grid _body;
    private readonly Dictionary<string, TestResult> _results = new(StringComparer.Ordinal);
    private readonly List<string> _output = [];
    private CancellationTokenSource? _running;

    public TestsView()
    {
        _runAll = Ui.Small("Run all", "Run every test (sinew test)");
        _runAll.Click += async (_, _) => await RunAsync();
        _runOne = Ui.Flat("Run", "Run the selected test");
        _runOne.Click += async (_, _) =>
        {
            if (Selected is { } file)
            {
                await RunAsync(file);
            }
        };
        _update = Ui.Flat("Update", "Write the selected test's .out file from what it prints now (sinew test --update)");
        _update.Click += async (_, _) =>
        {
            if (Selected is { } file)
            {
                await RunAsync(file, update: true);
            }
        };
        _stop = Ui.Flat("Stop", "Stop the tests");
        _stop.Click += (_, _) => Stop();
        var add = Ui.Flat("New", "Make a new test in the tests folder");
        add.Click += (_, _) => NewTestRequested?.Invoke();
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(6, 6, 4, 4), Children = { _runAll, _runOne, _update, _stop, add } };
        SetDock(toolbar, Avalonia.Controls.Dock.Top);
        Children.Add(toolbar);
        SetDock(_summary, Avalonia.Controls.Dock.Bottom);
        Children.Add(_summary);

        _details = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = Mono,
            FontSize = 12,
            BorderThickness = new Thickness(0),
            Margin = new Thickness(4, 0, 4, 4),
            IsVisible = false,
        };
        _list.SelectionChanged += (_, _) => ShowDetails();
        _list.DoubleTapped += (_, _) => OpenSelected();
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                OpenSelected();
                e.Handled = true;
            }
        };
        _body = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        Grid.SetRow(_details, 1);
        _details.MaxHeight = 220;
        _body.Children.Add(_list);
        _body.Children.Add(_details);
        _empty = Ui.EmptyState("No tests", "Open a project folder. Its tests are the .snw and .snwnb files under tests/.");
        Children.Add(new Panel { Children = { _empty, _body } });
        Show(null);
    }

    /// <summary>The project on show, or null.</summary>
    public SinewProject? Project { get; private set; }

    /// <summary>The tests listed, as full paths.</summary>
    public IReadOnlyList<string> Tests { get; private set; } = [];

    /// <summary>What the last run said about each test, by full path.</summary>
    public IReadOnlyDictionary<string, TestResult> Results => _results;

    /// <summary>The line under the list, such as "3 tests passed".</summary>
    public string Summary => _summary.Text ?? "";

    /// <summary>The selected test, or null.</summary>
    public string? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as string;

    /// <summary>Raised with the path of a test the person opened.</summary>
    public event Action<string>? FileOpened;

    /// <summary>Raised when the person asks for a new test.</summary>
    public event Action? NewTestRequested;

    /// <summary>Raised when a run starts, so the window can bring the pane forward.</summary>
    public event Action? RunStarted;

    /// <summary>Lists the tests of <paramref name="project"/>, keeping what is known about the ones still there.</summary>
    public void Show(SinewProject? project)
    {
        if (project?.Folder != Project?.Folder)
        {
            _results.Clear();
        }

        Project = project;
        Tests = project is null ? [] : TestRun.Find(project.TestsFolder);
        _empty.IsVisible = project is null || Tests.Count == 0;
        _body.IsVisible = !_empty.IsVisible;
        _runAll.IsEnabled = _runOne.IsEnabled = _update.IsEnabled = Tests.Count > 0 && _running is null;
        _stop.IsEnabled = _running is not null;
        Fill();
        if (_running is null && _results.Count == 0)
        {
            _summary.Text = Tests.Count == 0 ? "" : $"{Plural(Tests.Count, "test")}, not run yet";
        }
    }

    /// <summary>
    /// Runs every test, or only <paramref name="file"/>; with <paramref name="update"/> writes its golden file instead.
    /// Returns sinew's exit code (-1 when it could not start or was stopped).
    /// </summary>
    public async Task<int> RunAsync(string? file = null, bool update = false)
    {
        if (Project is null || _running is not null)
        {
            return -1;
        }

        var arguments = new List<string> { "test" };
        if (file is not null)
        {
            arguments.Add(Path.GetRelativePath(Project.Folder, file));
        }

        if (update)
        {
            arguments.Add("--update");
        }

        var cancel = _running = new CancellationTokenSource();
        foreach (string test in file is null ? Tests : [file])
        {
            _results[test] = new TestResult(test, TestOutcome.Running, "");
        }

        lock (_output)
        {
            _output.Clear();
        }

        Show(Project);
        _summary.Text = update ? "Updating the golden file…" : "Running…";
        RunStarted?.Invoke();
        int code;
        try
        {
            code = await SinewRunner.RunAsync(arguments, Project.Folder, line =>
            {
                lock (_output)
                {
                    _output.Add(line);
                }
            }, cancel.Token);
        }
        catch (OperationCanceledException)
        {
            code = -1;
        }
        catch (Exception ex) when (ex is FileNotFoundException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            code = -1;
            lock (_output)
            {
                _output.Add(ex.Message);
            }
        }
        finally
        {
            _running = null;
            cancel.Dispose();
        }

        List<string> lines;
        lock (_output)
        {
            lines = [.. _output];
        }

        var parsed = TestRun.Parse(lines, Project.Folder);
        foreach (var result in parsed)
        {
            _results[result.File] = result;
        }

        // A test that was running but is not in the output did not get to run (stopped, or sinew failed first).
        foreach (var (test, result) in _results.ToList())
        {
            if (result.Outcome == TestOutcome.Running)
            {
                _results[test] = new TestResult(test, TestOutcome.NotRun, string.Join("\n", lines.Where(l => !l.StartsWith("ok    ", StringComparison.Ordinal))));
            }
        }

        Show(Project);
        int passed = parsed.Count(r => r.Outcome == TestOutcome.Passed), failed = parsed.Count(r => r.Outcome == TestOutcome.Failed);
        _summary.Text = code == -1 && parsed.Count == 0
            ? (lines.LastOrDefault(l => l.Length > 0) ?? "Stopped")
            : update ? "Golden file written"
            : failed == 0 ? $"{Plural(passed, "test")} passed" : $"{failed} of {Plural(parsed.Count, "test")} failed, {passed} passed";
        ShowDetails();
        return code;
    }

    /// <summary>Stops the running tests, if any.</summary>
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

    private void Fill()
    {
        string? selected = Selected;
        _list.Items.Clear();
        foreach (string test in Tests)
        {
            var outcome = _results.TryGetValue(test, out var result) ? result.Outcome : TestOutcome.NotRun;
            var (mark, brush) = outcome switch
            {
                TestOutcome.Passed => ("✓", "StudioSuccessBrush"),
                TestOutcome.Failed => ("✗", "StudioErrorBrush"),
                TestOutcome.Running => ("…", "StudioAccentBrush"),
                _ => ("○", "StudioMutedBrush"),
            };
            var markText = new TextBlock { Text = mark, Width = 14, TextAlignment = TextAlignment.Center, FontWeight = FontWeight.Bold };
            if (Application.Current?.TryFindResource(brush, Application.Current.ActualThemeVariant, out object? found) == true && found is IBrush color)
            {
                markText.Foreground = color;
            }

            string name = Project is null ? Path.GetFileName(test) : Path.GetRelativePath(Project.TestsFolder, test).Replace('\\', '/');
            bool golden = File.Exists(Path.ChangeExtension(test, ".out"));
            var item = new ListBoxItem
            {
                Tag = test,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        markText,
                        new TextBlock { Text = name },
                        new TextBlock { Text = golden ? "golden" : "", Classes = { "hint" }, FontSize = 11, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            ToolTip.SetTip(item, test);
            item.ContextMenu = Ui.Menu(
                Ui.Item("Run this test", () => _ = RunAsync(test)),
                Ui.Item(golden ? "Update its .out file" : "Write its .out file", () => _ = RunAsync(test, update: true)),
                null,
                Ui.Item("Open", () => FileOpened?.Invoke(test)),
                File.Exists(Path.ChangeExtension(test, ".out")) ? Ui.Item("Open its .out file", () => FileOpened?.Invoke(Path.ChangeExtension(test, ".out"))) : null,
                null,
                Ui.Item("Run all tests", () => _ = RunAsync()));
            _list.Items.Add(item);
            if (test == selected)
            {
                _list.SelectedItem = item;
            }
        }
    }

    private void ShowDetails()
    {
        string? text = Selected is { } file && _results.TryGetValue(file, out var result) && result.Details.Length > 0 ? result.Details : null;
        _details.Text = text;
        _details.IsVisible = text is not null;
    }

    private void OpenSelected()
    {
        if (Selected is { } file && File.Exists(file))
        {
            FileOpened?.Invoke(file);
        }
    }

    private static string Plural(int count, string word) => count == 1 ? $"1 {word}" : $"{count} {word}s";
}
