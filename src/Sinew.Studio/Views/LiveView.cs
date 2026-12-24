using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Sinew.Studio.Session;

namespace Sinew.Studio.Views;

/// <summary>
/// The Live pane: runs the file in front the way <c>sinew watch</c> does and keeps its output up to date. It lists
/// what the file watches and when each last changed, and redraws the output (text, tables, charts and errors) when a
/// watched file or query changes. Pause stops following changes until Resume; Refresh reads every source now.
/// </summary>
internal sealed class LiveView : DockPanel
{
    private static readonly FontFamily Mono = new("Cascadia Code, Consolas, Menlo, DejaVu Sans Mono, monospace");

    private readonly Button _start, _pause, _refresh, _stop;
    private readonly TextBlock _header = new() { Classes = { "hint" }, Margin = new Thickness(8, 2), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _sources = new() { Margin = new Thickness(8, 0, 8, 4), Spacing = 1 };
    private readonly TextBlock _notes = new() { Classes = { "hint" }, Margin = new Thickness(8, 0, 8, 4), TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly StackPanel _blocks = new() { Margin = new Thickness(6, 4), Spacing = 2 };
    private readonly ScrollViewer _scroll;
    private readonly StackPanel _empty;
    private readonly List<Bitmap> _bitmaps = [];
    private LiveHost? _host;
    private int _generation;

    public LiveView()
    {
        _start = Ui.Small("Go live", "Run the file in front and redraw its output whenever a file or query it watches changes (sinew watch)");
        _start.Click += async (_, _) => await StartAsync();
        _pause = Ui.Flat("Pause", "Stop following changes for now");
        _pause.Click += (_, _) => TogglePause();
        _refresh = Ui.Flat("↻", "Read every watched source again now");
        _refresh.Click += async (_, _) => await RefreshAsync();
        _stop = Ui.Flat("Stop", "Stop the live run");
        _stop.Click += (_, _) => Stop();
        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 4, LineSpacing = 4, Margin = new Thickness(6, 6, 4, 4), Children = { _start, _pause, _refresh, _stop } };
        SetDock(toolbar, Avalonia.Controls.Dock.Top);
        Children.Add(toolbar);
        var top = new StackPanel { Children = { _header, _sources, _notes } };
        SetDock(top, Avalonia.Controls.Dock.Top);
        Children.Add(top);

        _scroll = new ScrollViewer
        {
            Content = _blocks,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        _empty = Ui.EmptyState("Nothing live", "Go live runs the file in front the way sinew watch does. When a file or query it watches changes (watch \"data/*.csv\" as data), its live values are worked out again and this pane redraws.");
        Children.Add(new Panel { Children = { _empty, _scroll } });
        Draw(null);
    }

    /// <summary>The file Go live runs: the saved .snw file in front, or null.</summary>
    public Func<string?>? Script { get; set; }

    /// <summary>The project folder of the window, or null.</summary>
    public Func<string?>? ProjectFolder { get; set; }

    /// <summary>Raised when a live run starts, so the window can bring the pane forward.</summary>
    public event Action? Started;

    /// <summary>What the pane shows now; null when nothing runs live.</summary>
    public LiveState? State { get; private set; }

    /// <summary>The live run, or null.</summary>
    public LiveHost? Host => _host;

    /// <summary>The line under the buttons: the file, what it watches and the last update.</summary>
    public string Header => _header.Text ?? "";

    /// <summary>The text of every block, in order, as shown.</summary>
    public string Output => string.Join("\n", State?.Blocks.Select(b => b.Error ?? b.Text) ?? []);

    /// <summary>The number of charts shown.</summary>
    public int PictureCount => State?.Blocks.Sum(b => b.Pictures.Count) ?? 0;

    /// <summary>Runs the file in front live; says why not in the header when there is no saved Sinew file.</summary>
    public async Task<bool> StartAsync()
    {
        if (Script?.Invoke() is not { } file)
        {
            Stop();
            _header.Text = "Open and save a .snw file to run it live.";
            return false;
        }

        return await StartAsync(file);
    }

    /// <summary>Runs <paramref name="file"/> live, stopping any earlier live run.</summary>
    public async Task<bool> StartAsync(string file, TimeSpan? tick = null)
    {
        Stop();
        int generation = ++_generation;
        _header.Text = $"Starting {Path.GetFileName(file)}…";
        _start.IsEnabled = false;
        Started?.Invoke();
        try
        {
            var host = await LiveHost.StartAsync(file, ProjectFolder?.Invoke(), tick);
            if (generation != _generation)
            {
                host.Dispose();
                return false;
            }

            _host = host;
            host.Updated += state => Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_host, host))
                {
                    Draw(state);
                }
            });
            Draw(host.State);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Draw(null);
            _header.Text = $"Could not run {Path.GetFileName(file)}: {ex.Message}";
            return false;
        }
        finally
        {
            _start.IsEnabled = true;
        }
    }

    /// <summary>Pauses or resumes following changes.</summary>
    public void TogglePause()
    {
        if (_host is not { } host)
        {
            return;
        }

        host.SetPaused(!host.Paused);
        Draw(host.State);
    }

    /// <summary>Reads every watched source again now.</summary>
    public async Task RefreshAsync()
    {
        if (_host is { } host)
        {
            try
            {
                var state = await host.RefreshAsync();
                if (ReferenceEquals(_host, host))
                {
                    Draw(state);
                }
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>Stops the live run, keeping its last output on the pane.</summary>
    public void Stop()
    {
        _generation++;
        if (_host is { } host)
        {
            _host = null;
            host.Dispose();
            if (State is { } last)
            {
                Draw(last with { Paused = false }, stopped: true);
            }
        }
    }

    private void Draw(LiveState? state, bool stopped = false)
    {
        State = state;
        bool running = _host is not null;
        _pause.IsEnabled = running && (_host?.HasSources ?? false);
        _refresh.IsEnabled = running && (_host?.HasSources ?? false);
        _stop.IsEnabled = running;
        _pause.Content = state?.Paused == true ? "Resume" : "Pause";
        ToolTip.SetTip(_pause, state?.Paused == true ? "Follow changes again" : "Stop following changes for now");
        _empty.IsVisible = state is null;
        _scroll.IsVisible = state is not null;
        _blocks.Children.Clear();
        _sources.Children.Clear();
        foreach (var bitmap in _bitmaps)
        {
            bitmap.Dispose();
        }

        _bitmaps.Clear();
        if (state is null)
        {
            _header.Text = "";
            _notes.IsVisible = false;
            return;
        }

        _header.Text = HeaderText(state, stopped);
        foreach (var source in state.Sources)
        {
            string when = source.ChangedAt is { } at ? $"changed {at:HH:mm:ss}" : "not changed yet";
            var line = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Text = $"{source.Name}  {source.What}  ·  {when}" };
            ToolTip.SetTip(line, $"watch {source.What} as {source.Name}");
            _sources.Children.Add(line);
        }

        _notes.Text = string.Join("\n", state.Notes);
        _notes.IsVisible = state.Notes.Count > 0;

        if (state.Error is { } error)
        {
            _blocks.Children.Add(ErrorText(error));
        }

        foreach (var block in state.Blocks)
        {
            if (block.Error is { } blockError)
            {
                _blocks.Children.Add(ErrorText(blockError));
                continue;
            }

            AddText(block);
        }
    }

    private static string HeaderText(LiveState state, bool stopped)
    {
        string file = Path.GetFileName(state.File);
        string watching = state.Sources.Count switch
        {
            0 => "watches nothing, so it will not redraw (add a line such as watch \"data/*.csv\" as data)",
            1 => "watching 1 source",
            int n => $"watching {n} sources",
        };
        string status = stopped ? "stopped" : state.Paused ? "paused" : "live";
        string updated = state.UpdatedAt is { } at
            ? $" · updated {at:HH:mm:ss}" + (state.LastChanged.Count > 0 ? $" ({string.Join(", ", state.LastChanged)} changed)" : "")
            : $" · started {state.StartedAt:HH:mm:ss}";
        string errors = state.Errors switch { 0 => "", 1 => " · 1 error", int n => $" · {n} errors" };
        return $"{file}: {status}, {watching}{(state.Sources.Count == 0 ? "" : updated)}{errors}";
    }

    private void AddText(LiveBlockView block)
    {
        string[] parts = block.Text.Split(SessionHost.ChartLine);
        for (int i = 0; i < parts.Length; i++)
        {
            string part = i == 0 ? parts[i].TrimEnd('\n') : parts[i].Trim('\n');
            if (part.Length > 0)
            {
                var text = new SelectableTextBlock { FontFamily = Mono, FontSize = 12, TextWrapping = TextWrapping.NoWrap };
                StyledRuns.Append(text, StyledText.Parse(part));
                _blocks.Children.Add(text);
            }

            if (i < parts.Length - 1 && i < block.Pictures.Count && Picture(block.Pictures[i]) is { } image)
            {
                _blocks.Children.Add(image);
            }
        }
    }

    private Image? Picture(byte[] png)
    {
        try
        {
            using var stream = new MemoryStream(png);
            var bitmap = new Bitmap(stream);
            _bitmaps.Add(bitmap);
            return new Image { Source = bitmap, Stretch = Stretch.Uniform, MaxHeight = 360, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4) };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    private static SelectableTextBlock ErrorText(string text) => new()
    {
        Text = text.TrimEnd('\n'),
        FontFamily = Mono,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Foreground = Application.Current?.FindResource("StudioErrorBrush") as IBrush,
    };
}
