using System.Text.RegularExpressions;
using BarPos.Sinew.Runtime;

namespace Sinew.Studio.Session;

/// <summary>One top-level statement of a live program as the Live pane shows it.</summary>
/// <param name="Line">The 1-based line the statement starts on.</param>
/// <param name="Text">What it printed, with each chart replaced by <see cref="SessionHost.ChartLine"/>.</param>
/// <param name="Pictures">The charts it drew, as PNGs, in the order of the chart lines in <paramref name="Text"/>.</param>
/// <param name="Error">The formatted error of its last run, or null.</param>
internal sealed record LiveBlockView(int Line, string Text, IReadOnlyList<byte[]> Pictures, string? Error);

/// <summary>A source the program watches.</summary>
/// <param name="Name">The table name after <c>as</c>.</param>
/// <param name="What">What is watched, as the watch line says it (a file, a glob, a reader or a query and its interval).</param>
/// <param name="ChangedAt">When a change to it was last picked up (local time), or null when it has not changed since the start.</param>
internal sealed record LiveSourceView(string Name, string What, DateTime? ChangedAt);

/// <summary>Everything the Live pane shows about a live run at one moment.</summary>
internal sealed record LiveState(
    string File,
    IReadOnlyList<LiveBlockView> Blocks,
    IReadOnlyList<LiveSourceView> Sources,
    DateTime StartedAt,
    DateTime? UpdatedAt,
    IReadOnlyList<string> LastChanged,
    int Updates,
    IReadOnlyList<string> Notes,
    string? Error,
    bool Paused)
{
    /// <summary>The number of statements whose last run failed.</summary>
    public int Errors => Blocks.Count(b => b.Error is not null);
}

/// <summary>
/// Runs a file the way <c>sinew watch</c> does, in an engine of its own (not the console session): it is run once,
/// then its watched files and queries are checked a few times a second; when one changes, the live bindings that use
/// it are recomputed and the statements that show, save or check them run again. Pausing stops the checks.
/// Every call into the engine happens under one lock on a worker thread.
/// </summary>
internal sealed partial class LiveHost : IDisposable
{
    private readonly object _lock = new();
    private readonly SinewEngine _engine;
    private readonly SinewLive _live;
    private readonly string _program;
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, DateTime> _changedAt = new(StringComparer.Ordinal);
    private readonly List<string> _notes = [];
    private IReadOnlyList<string> _lastChanged = [];
    private DateTime? _updatedAt;
    private int _updates;
    private bool _paused;
    private bool _disposed;

    private LiveHost(string file, SinewEngine engine, SinewLive live, string program, IEnumerable<string> notes)
    {
        File = file;
        _engine = engine;
        _live = live;
        _program = program;
        _notes.AddRange(notes);
        StartedAt = DateTime.Now;
    }

    /// <summary>The file that runs live.</summary>
    public string File { get; }

    public DateTime StartedAt { get; }

    /// <summary>True when the program watches files or queries, so there is something to follow.</summary>
    public bool HasSources => _live.HasSources;

    /// <summary>Whether the checks are paused.</summary>
    public bool Paused
    {
        get
        {
            lock (_lock)
            {
                return _paused;
            }
        }
    }

    /// <summary>Raised on a worker thread after a refresh changed something, with the new state.</summary>
    public event Action<LiveState>? Updated;

    /// <summary>
    /// Runs <paramref name="file"/> live. Relative file names are read from the file's folder; the project is the one
    /// around <paramref name="projectPath"/> (or around the file when null). Checks start right away, every
    /// <paramref name="tick"/> (a quarter of a second when null), unless the program watches nothing.
    /// </summary>
    public static Task<LiveHost> StartAsync(string file, string? projectPath = null, TimeSpan? tick = null) => Task.Run(() =>
    {
        string full = Path.GetFullPath(file);
        string folder = Path.GetDirectoryName(full)!;
        var notes = new StringWriter();
        var engine = SinewEngine.Create(new SinewOptions
        {
            BaseDirectory = folder,
            ProjectPath = projectPath ?? folder,
            TerminalWidth = 100,
            TerminalGraphics = "kitty",
            TerminalColor = true,
            Output = TextWriter.Null,
            Notes = notes,
        });
        try
        {
            string program = SinewEngine.ReadProgram(full);
            var live = engine.RunLive(program, Path.GetFileName(full));
            var host = new LiveHost(full, engine, live, program, Lines(notes.ToString()));
            if (live.HasSources)
            {
                _ = host.LoopAsync(tick ?? TimeSpan.FromMilliseconds(250));
            }

            return host;
        }
        catch
        {
            engine.Dispose();
            throw;
        }
    });

    /// <summary>What the pane shows now.</summary>
    public LiveState State
    {
        get
        {
            lock (_lock)
            {
                return Snapshot();
            }
        }
    }

    /// <summary>Stops or starts the checks. While paused, changes wait; resuming picks them up.</summary>
    public void SetPaused(bool paused)
    {
        lock (_lock)
        {
            _paused = paused;
        }
    }

    /// <summary>Checks the watched sources once now; returns the new state when something was refreshed, else null.</summary>
    public LiveState? PollNow()
    {
        lock (_lock)
        {
            if (_disposed || _live.Poll() is not { } update)
            {
                return null;
            }

            return Record(update);
        }
    }

    /// <summary>Reads every watched source again now, changed or not, and re-runs what depends on them.</summary>
    public Task<LiveState> RefreshAsync() => Task.Run(() =>
    {
        LiveState state;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            state = Record(_live.Refresh());
        }

        Updated?.Invoke(state);
        return state;
    });

    private async Task LoopAsync(TimeSpan tick)
    {
        using var timer = new PeriodicTimer(tick);
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
            {
                LiveState? state = null;
                try
                {
                    lock (_lock)
                    {
                        if (!_paused && !_disposed && _live.Poll() is { } update)
                        {
                            state = Record(update);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
                {
                    // A file that vanished or is locked for a moment: the next check tries again.
                }

                if (state is not null)
                {
                    Updated?.Invoke(state);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private LiveState Record(SinewLiveUpdate update)
    {
        var now = DateTime.Now;
        foreach (string name in update.Changed)
        {
            _changedAt[name] = now;
        }

        _lastChanged = update.Changed;
        _updatedAt = now;
        _updates++;
        _notes.Clear();
        _notes.AddRange(update.Notes.SelectMany(Lines));
        return Snapshot();
    }

    private LiveState Snapshot()
    {
        var blocks = new List<LiveBlockView>();
        foreach (var block in _live.Blocks)
        {
            var pictures = new List<byte[]>();
            string text = KittyPictures.Extract(block.Output, pictures);
            blocks.Add(new LiveBlockView(block.Line, text, pictures, block.Error?.Formatted));
        }

        var sources = _live.Sources
            .Select(name => new LiveSourceView(name, DescribeSource(_program, name), _changedAt.TryGetValue(name, out var at) ? at : null))
            .ToList();
        return new LiveState(File, blocks, sources, StartedAt, _updatedAt, _lastChanged, _updates, [.. _notes],
            _live.Result.Error?.Formatted, _paused);
    }

    /// <summary>
    /// What the watch line of <paramref name="name"/> watches, as written: <c>watch "logs/*.csv" as logs</c> gives
    /// <c>"logs/*.csv"</c>, and <c>watch sql db "select …" as v every 5 min</c> gives <c>sql db "select …" every 5 min</c>.
    /// </summary>
    internal static string DescribeSource(string program, string name)
    {
        foreach (string line in program.Split('\n'))
        {
            var match = WatchLine().Match(StripComment(line.TrimEnd('\r')).TrimEnd());
            if (match.Success && match.Groups["name"].Value == name)
            {
                string rest = match.Groups["rest"].Value.Trim();
                return rest.Length == 0 ? match.Groups["what"].Value.Trim() : $"{match.Groups["what"].Value.Trim()} {rest}";
            }
        }

        return "";
    }

    // A # outside a string starts a comment.
    private static string StripComment(string text)
    {
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && quoted)
            {
                i++;
            }
            else if (text[i] == '"')
            {
                quoted = !quoted;
            }
            else if (text[i] == '#' && !quoted)
            {
                return text[..i];
            }
        }

        return text;
    }

    private static IEnumerable<string> Lines(string text)
        => text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0);

    [GeneratedRegex("""^\s*watch\s+(?<what>.+)\s+as\s+(?<name>[\p{L}_][\p{L}\p{N}_]*)(?<rest>(\s.*)?)$""")]
    private static partial Regex WatchLine();

    /// <summary>Stops the checks and closes the engine.</summary>
    public void Dispose()
    {
        _stop.Cancel();
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _engine.Dispose();
        }
    }
}
