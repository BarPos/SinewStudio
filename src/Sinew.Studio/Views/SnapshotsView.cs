using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Sinew.Studio.Projects;

namespace Sinew.Studio.Views;

/// <summary>
/// The Snapshots pane: the snapshots of the project (<c>sinew run --snapshot</c>), newest first. Snapshot runs the
/// file in front and keeps its inputs; Replay runs a snapshot again on the inputs it kept; Compare runs the file in
/// front on today's data and on the snapshot's, and shows what changed in its output.
/// </summary>
internal sealed class SnapshotsView : DockPanel
{
    private static readonly FontFamily Mono = new("Cascadia Code, Consolas, Menlo, DejaVu Sans Mono, monospace");

    private readonly ListBox _list = new() { Margin = new Thickness(2, 0), SelectionMode = SelectionMode.Single };
    private readonly SelectableTextBlock _output;
    private readonly ScrollViewer _outputScroll;
    private readonly TextBlock _summary = new() { Classes = { "hint" }, Margin = new Thickness(8, 2), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _take, _replay, _compare, _stop;
    private readonly StackPanel _empty;
    private readonly Grid _body;
    private CancellationTokenSource? _running;
    private string? _folder;

    public SnapshotsView()
    {
        _take = Ui.Small("Snapshot", "Run the file in front and keep a copy of everything it reads (sinew run --snapshot)");
        _take.Click += async (_, _) => await TakeAsync();
        _replay = Ui.Flat("Replay", "Run the selected snapshot again on the inputs it kept (sinew run --replay)");
        _replay.Click += async (_, _) => await ReplayAsync(Selected);
        _compare = Ui.Flat("Compare", "Run the file in front on today's data and on the snapshot's, and show what changed");
        _compare.Click += async (_, _) => await CompareAsync(Selected);
        _stop = Ui.Flat("Stop", "Stop the run");
        _stop.Click += (_, _) => Stop();
        var refresh = Ui.Flat("↻", "List the snapshots again");
        refresh.Click += async (_, _) => await RefreshAsync();
        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 4, LineSpacing = 4, Margin = new Thickness(6, 6, 4, 4), Children = { _take, _replay, _compare, _stop, refresh } };
        SetDock(toolbar, Avalonia.Controls.Dock.Top);
        Children.Add(toolbar);
        SetDock(_summary, Avalonia.Controls.Dock.Bottom);
        Children.Add(_summary);

        _output = new SelectableTextBlock { FontFamily = Mono, FontSize = 12, Margin = new Thickness(6, 4), TextWrapping = TextWrapping.NoWrap };
        _outputScroll = new ScrollViewer
        {
            Content = _output,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            MaxHeight = 260,
            IsVisible = false,
        };
        _list.SelectionChanged += (_, _) => UpdateButtons();
        _list.DoubleTapped += async (_, _) => await ReplayAsync(Selected);
        _list.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await ReplayAsync(Selected);
            }
            else if (e.Key == Key.Delete && Selected is { } snapshot)
            {
                e.Handled = true;
                await RemoveAsync(snapshot);
            }
        };
        _body = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        Grid.SetRow(_outputScroll, 1);
        _body.Children.Add(_list);
        _body.Children.Add(_outputScroll);
        _empty = Ui.EmptyState("No snapshots", "Snapshot runs the file in front and keeps a copy of every file and query it reads, so you can run it again on the same data later.");
        Children.Add(new Panel { Children = { _empty, _body } });
        Show(null);
    }

    /// <summary>The script a new snapshot or a comparison runs: the saved .snw file in front, or null.</summary>
    public Func<string?>? Script { get; set; }

    /// <summary>Asks the person to confirm before a snapshot is deleted; true to delete.</summary>
    public Func<SnapshotEntry, Task<bool>>? ConfirmRemove { get; set; }

    /// <summary>The snapshots listed, newest first.</summary>
    public IReadOnlyList<SnapshotEntry> Snapshots { get; private set; } = [];

    /// <summary>The selected snapshot, or null.</summary>
    public SnapshotEntry? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as SnapshotEntry;

    /// <summary>What the last replay or comparison showed.</summary>
    public string Output => _output.Text ?? "";

    /// <summary>The line under the list.</summary>
    public string Summary => _summary.Text ?? "";

    /// <summary>Raised when a run starts, so the window can bring the pane forward.</summary>
    public event Action? RunStarted;

    /// <summary>Shows the snapshots of the project in <paramref name="folder"/> (null for none).</summary>
    public void Show(string? folder)
    {
        bool changed = folder != _folder;
        _folder = folder;
        if (changed)
        {
            Snapshots = [];
            _output.Text = "";
            _outputScroll.IsVisible = false;
            _summary.Text = "";
            Fill();
            _ = RefreshAsync();
        }
    }

    /// <summary>Lists the snapshots again.</summary>
    public async Task RefreshAsync()
    {
        string? folder = _folder;
        if (folder is null)
        {
            Snapshots = [];
            Fill();
            return;
        }

        try
        {
            var list = await ProjectSnapshots.ListAsync(folder);
            if (folder == _folder)
            {
                Snapshots = list;
                Fill();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            Snapshots = [];
            Fill();
            _summary.Text = ex.Message;
        }
    }

    /// <summary>Runs the file in front with --snapshot; returns the new snapshot, or null.</summary>
    public async Task<SnapshotEntry?> TakeAsync()
    {
        if (_folder is not { } folder || Script?.Invoke() is not { } script)
        {
            _summary.Text = "Save the .snw file to take a snapshot of it.";
            return null;
        }

        var before = Snapshots.Select(s => s.Directory).ToHashSet(StringComparer.Ordinal);
        var run = await RunAsync($"Taking a snapshot of {Path.GetFileName(script)}…", cancel => ProjectSnapshots.TakeAsync(folder, script, cancel));
        if (run is null)
        {
            return null;
        }

        await RefreshAsync();
        var taken = Snapshots.FirstOrDefault(s => !before.Contains(s.Directory));
        ShowOutput(run.Lines.Where(l => !l.StartsWith("note: snapshot saved", StringComparison.Ordinal)));
        _summary.Text = taken is null ? Failed(run) : $"Snapshot {taken.Name} taken: {taken.Inputs}";
        Select(taken);
        return taken;
    }

    /// <summary>Runs <paramref name="snapshot"/> again on its inputs; returns sinew's exit code (-1 when it did not run).</summary>
    public async Task<int> ReplayAsync(SnapshotEntry? snapshot)
    {
        if (_folder is not { } folder || snapshot is null)
        {
            return -1;
        }

        var run = await RunAsync($"Replaying {snapshot.Name}…", cancel => ProjectSnapshots.ReplayAsync(folder, snapshot.Directory, null, cancel));
        if (run is null)
        {
            return -1;
        }

        ShowOutput(run.Lines);
        _summary.Text = run.ExitCode == 0 ? $"Replayed {snapshot.Name} on the data of {snapshot.TakenAt.ToLocalTime():yyyy-MM-dd HH:mm}" : Failed(run);
        return run.ExitCode;
    }

    /// <summary>
    /// Runs the file in front on today's data and on <paramref name="snapshot"/>'s, and shows the lines of output that
    /// differ. Returns how many lines changed, or -1 when it could not compare.
    /// </summary>
    public async Task<int> CompareAsync(SnapshotEntry? snapshot)
    {
        if (_folder is not { } folder || snapshot is null)
        {
            return -1;
        }

        string? script = Script?.Invoke();
        string shown = script is null ? snapshot.Script : Path.GetFileName(script);
        SnapshotRun? then = null, now = null;
        var done = await RunAsync($"Comparing {shown} now with {snapshot.Name}…", async cancel =>
        {
            then = await ProjectSnapshots.ReplayAsync(folder, snapshot.Directory, script, cancel);
            now = await ProjectSnapshots.RunLiveAsync(folder, script ?? Path.Combine(folder, snapshot.Script), cancel);
            return now;
        });
        if (done is null || then is null || now is null)
        {
            return -1;
        }

        var lines = LineDiff.Compare(then.Lines, now.Lines);
        int changed = lines.Count(l => l.Kind != ' ');
        _output.Inlines?.Clear();
        _output.Text = null;
        foreach (var line in lines)
        {
            var run = new Avalonia.Controls.Documents.Run((line.Kind == ' ' ? "  " : line.Kind + " ") + line.Text + "\n");
            if (line.Kind != ' ' && Application.Current?.TryFindResource(line.Kind == '+' ? "StudioSuccessBrush" : "StudioErrorBrush", Application.Current.ActualThemeVariant, out object? found) == true && found is IBrush brush)
            {
                run.Foreground = brush;
            }

            _output.Inlines ??= [];
            _output.Inlines.Add(run);
        }

        _outputScroll.IsVisible = lines.Count > 0;
        string Pl(int n) => n == 1 ? "1 line" : $"{n} lines";
        _summary.Text = then.ExitCode != 0
            ? "The replay failed: " + Failed(then)
            : changed == 0 ? $"{shown} prints the same on today's data as on {snapshot.Name}"
            : $"{Pl(lines.Count(l => l.Kind == '-'))} of the snapshot's output changed into {Pl(lines.Count(l => l.Kind == '+'))} (- then, + now)";
        LastComparison = lines;
        return changed;
    }

    /// <summary>The lines of the last comparison, for the smoke test.</summary>
    public IReadOnlyList<LineDiff.Line> LastComparison { get; private set; } = [];

    /// <summary>Deletes <paramref name="snapshot"/> after asking; returns whether it was deleted.</summary>
    public async Task<bool> RemoveAsync(SnapshotEntry snapshot)
    {
        if (_folder is not { } folder || (ConfirmRemove is not null && !await ConfirmRemove(snapshot)))
        {
            return false;
        }

        var (ok, message) = await ProjectSnapshots.RemoveAsync(folder, snapshot.Directory);
        _summary.Text = message;
        await RefreshAsync();
        return ok;
    }

    /// <summary>Stops the run, if any.</summary>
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

    private async Task<SnapshotRun?> RunAsync(string status, Func<CancellationToken, Task<SnapshotRun>> run)
    {
        if (_running is not null)
        {
            return null;
        }

        var cancel = _running = new CancellationTokenSource();
        UpdateButtons();
        _summary.Text = status;
        RunStarted?.Invoke();
        try
        {
            return await run(cancel.Token);
        }
        catch (OperationCanceledException)
        {
            _summary.Text = "Stopped";
            return null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _summary.Text = ex.Message;
            return null;
        }
        finally
        {
            _running = null;
            cancel.Dispose();
            UpdateButtons();
        }
    }

    private void ShowOutput(IEnumerable<string> lines)
    {
        _output.Inlines?.Clear();
        _output.Text = string.Join("\n", lines);
        _outputScroll.IsVisible = _output.Text.Length > 0;
    }

    private static string Failed(SnapshotRun run) => run.Lines.LastOrDefault(l => l.Trim().Length > 0) ?? $"sinew stopped with exit code {run.ExitCode}";

    private void Select(SnapshotEntry? snapshot)
    {
        if (snapshot is null)
        {
            return;
        }

        _list.SelectedItem = _list.Items.OfType<ListBoxItem>().FirstOrDefault(i => (i.Tag as SnapshotEntry)?.Directory == snapshot.Directory);
    }

    private void Fill()
    {
        string? selected = Selected?.Directory;
        _list.Items.Clear();
        foreach (var snapshot in Snapshots)
        {
            var item = new ListBoxItem
            {
                Tag = snapshot,
                Content = new StackPanel
                {
                    Spacing = 1,
                    Children =
                    {
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 8,
                            Children =
                            {
                                new TextBlock { Text = snapshot.TakenAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) },
                                new TextBlock { Text = Path.GetFileName(snapshot.Script), FontWeight = FontWeight.SemiBold },
                            },
                        },
                        new TextBlock { Text = snapshot.Inputs + (snapshot.Arguments.Count > 0 ? " · " + string.Join(' ', snapshot.Arguments) : ""), Classes = { "hint" }, FontSize = 11 },
                    },
                },
            };
            ToolTip.SetTip(item, snapshot.Files.Count == 0 ? snapshot.Directory : snapshot.Directory + "\nRead: " + string.Join(", ", snapshot.Files));
            item.ContextMenu = Ui.Menu(
                Ui.Item("Replay", () => _ = ReplayAsync(snapshot)),
                Ui.Item("Compare the file in front with it", () => _ = CompareAsync(snapshot)),
                null,
                Ui.Item("Delete the snapshot…", () => _ = RemoveAsync(snapshot)));
            _list.Items.Add(item);
            if (snapshot.Directory == selected)
            {
                _list.SelectedItem = item;
            }
        }

        _empty.IsVisible = Snapshots.Count == 0 && !_outputScroll.IsVisible;
        _body.IsVisible = !_empty.IsVisible;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        bool idle = _running is null;
        _take.IsEnabled = idle && _folder is not null;
        _replay.IsEnabled = _compare.IsEnabled = idle && Selected is not null;
        _stop.IsEnabled = !idle;
    }
}
