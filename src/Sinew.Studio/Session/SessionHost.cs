using BarPos.Sinew.Runtime;

namespace Sinew.Studio.Session;

/// <summary>
/// One console session: a Sinew engine that keeps its bindings between runs, like the REPL.
/// Runs go one at a time on a worker thread, so the window never waits for the engine. What a run
/// prints is passed on through <see cref="OutputWritten"/> while it runs, and a run can be cancelled.
/// </summary>
internal sealed partial class SessionHost : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly StreamingWriter _output;
    private readonly IUserInput? _userInput;
    private SinewEngine _engine;
    private bool _disposed;

    /// <param name="baseDirectory">The folder relative file names are read from at first.</param>
    /// <param name="userInput">Answers ask() and the other questions a script asks.</param>
    /// <param name="projectPath">
    /// Where to look for the project (sinew.toml) and its solution; the base folder when null.
    /// </param>
    public SessionHost(string? baseDirectory = null, IUserInput? userInput = null, string? projectPath = null)
    {
        _userInput = userInput;
        _output = new StreamingWriter(this);
        _engine = CreateEngine(baseDirectory ?? Environment.CurrentDirectory, projectPath);
    }

    private SinewEngine CreateEngine(string baseDirectory, string? projectPath) => SinewEngine.Create(new SinewOptions
    {
        BaseDirectory = baseDirectory,
        ProjectPath = projectPath,
        AllowRebinding = true,
        TerminalWidth = 100,
        // show draws charts as PNGs in the kitty protocol; the writer takes them out of the text for Plots.
        TerminalGraphics = "kitty",
        // Styled tables come with colour codes, which the console and notebooks draw (StyledText).
        TerminalColor = true,
        Output = _output,
        Shown = OnShown,
        UserInput = _userInput,
    });

    /// <summary>What the engine drew in the current run, in order: each show, and at the end the run's own value.</summary>
    private readonly List<SinewShown> _shown = [];

    /// <summary>The kinds of Sinew's own values; a plugin's value has a kind of its own, such as styled_table.</summary>
    private static bool IsPluginKind(string kind) => kind is not ("chart" or "sparkline" or "picture" or "table" or "report" or "text");

    /// <summary>Called on the worker thread, before the text of the value goes to the output.</summary>
    private void OnShown(SinewShown shown)
    {
        _shown.Add(shown);
        // A PNG comes as a kitty picture. For an SVG the text only describes it, so the writer puts the drawing there.
        if (shown.Kind == "picture" && !shown.Text.Contains('\u001b', StringComparison.Ordinal) && DrawSvg(shown) is { } png)
        {
            _output.Expect(shown.Text, png);
        }
    }

    private static byte[]? DrawSvg(SinewShown picture)
        => picture.Render(ShownFormat.Svg) is { } svg ? Previews.SvgFile.ToPng(svg) : null;

    /// <summary>The page of the last report or plugin value among <paramref name="shown"/>.</summary>
    private static string? PageOf(IEnumerable<SinewShown> shown)
        => shown.LastOrDefault(s => s.Kind == "report" || IsPluginKind(s.Kind))?.Render(ShownFormat.Html) is { } page
            ? System.Text.Encoding.UTF8.GetString(page)
            : null;

    /// <summary>The text a run prints, as it prints it. Raised on the worker thread.</summary>
    public event Action<string>? OutputWritten;

    /// <summary>A chart that show drew while a run went on, as a PNG. Raised on the worker thread.</summary>
    public event Action<byte[]>? PictureShown;

    /// <summary>The line the console and notebooks show where show drew a chart.</summary>
    public const string ChartLine = "(chart shown in Plots)";

    /// <summary>The message a cancelled run reports as its error.</summary>
    public const string CancelledMessage = "The run was cancelled.";

    /// <summary>
    /// The folder relative file names are read from. Studio sets it to the folder of the file a run comes from, so
    /// <c>read "data.csv"</c> in a script reads the file next to it.
    /// </summary>
    public string BaseDirectory
    {
        get => _engine.BaseDirectory;
        set => _engine.BaseDirectory = value;
    }

    /// <summary>The project folder (with sinew.toml) the session uses, which project_dir() returns; null outside a project.</summary>
    public string? ProjectDirectory => _engine.ProjectDirectory;

    /// <summary>The solution folder the project belongs to, which solution_dir() returns; null when there is none.</summary>
    public string? SolutionDirectory => _engine.SolutionDirectory;

    /// <summary>
    /// Starts the session afresh in the project around <paramref name="folder"/>, so changes to its sinew.toml (such as
    /// a new database under [databases]) apply. The session's values are removed.
    /// </summary>
    public async Task ReloadProjectAsync(string folder, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                var candidate = CreateEngine(_engine.BaseDirectory, folder);
                var old = _engine;
                _engine = candidate;
                old.Dispose();
            }, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Moves the session to the project around <paramref name="folder"/>: its settings, secrets, packages and
    /// project_dir(). When that is another project than the session's, the session starts afresh (its values are
    /// removed, as when RStudio opens another project) and this returns true; otherwise nothing changes.
    /// </summary>
    public async Task<bool> UseProjectAsync(string folder, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                var candidate = CreateEngine(folder, folder);
                if (SamePath(candidate.ProjectDirectory, _engine.ProjectDirectory))
                {
                    candidate.Dispose();
                    return false;
                }

                var old = _engine;
                _engine = candidate;
                old.Dispose();
                return true;
            }, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static bool SamePath(string? a, string? b)
        => a is null || b is null
            ? a == b
            : string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar),
                OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    /// <summary>Runs <paramref name="code"/> in the session and returns what it produced.</summary>
    /// <param name="baseDirectory">When set, the folder relative file names are read from, from this run on.</param>
    public async Task<RunOutcome> RunAsync(string code, string sourceName = "<console>", CancellationToken cancellationToken = default, string? baseDirectory = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (baseDirectory is not null && Directory.Exists(baseDirectory))
            {
                _engine.BaseDirectory = baseDirectory;
            }

            return await Task.Run(() => RunNow(code, sourceName, cancellationToken), CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Runs a notebook from the top in a fresh engine (not this session, so it shows what the file does on its own)
    /// and saves it as a page at <paramref name="targetPath"/>, HTML or Markdown by its extension.
    /// </summary>
    /// <returns>The errors of the cells that failed; the page is saved either way.</returns>
    public static Task<IReadOnlyList<SinewError>> RenderNotebookAsync(string text, string notebookPath, string targetPath)
        => Task.Run(() =>
        {
            using var engine = SinewEngine.Create(new SinewOptions
            {
                BaseDirectory = Path.GetDirectoryName(Path.GetFullPath(notebookPath)),
                Output = TextWriter.Null,
                Notes = TextWriter.Null,
            });
            return engine.SaveNotebook(text, notebookPath, targetPath);
        });

    /// <summary>The names bound in the session, with their types and previews. Never runs a table.</summary>
    public async Task<IReadOnlyList<SinewBinding>> GetBindingsAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _engine.Bindings;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Checks <paramref name="code"/> against the session's bindings without running it; returns the error and the warnings.</summary>
    public async Task<(SinewError? Error, IReadOnlyList<SinewError> Warnings)> CheckAsync(string code, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var error = _engine.CheckCode(code, "<agent>");
            return (error, _engine.Warnings);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Removes the named bindings from the session; returns the names that were bound.</summary>
    public Task<IReadOnlyList<string>> RemoveAsync(IEnumerable<string> names, CancellationToken cancellationToken = default)
        => WithEngineAsync<IReadOnlyList<string>>(engine => [.. names.Where(engine.Remove)], cancellationToken);

    /// <summary>Removes every binding from the session, as RStudio's broom does.</summary>
    public Task ClearAsync(CancellationToken cancellationToken = default)
        => WithEngineAsync(engine =>
        {
            engine.ClearBindings();
            return true;
        }, cancellationToken);

    /// <summary>The whole value bound to <paramref name="name"/> as the console prints it; null when it is not bound.</summary>
    public Task<string?> GetTextAsync(string name, CancellationToken cancellationToken = default)
        => WithEngineAsync(engine => engine.GetText(name), cancellationToken);

    // Waits for the run in progress, then calls the engine on a worker thread.
    private async Task<T> WithEngineAsync<T>(Func<SinewEngine, T> call, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => call(_engine), CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The rows of the table bound to <paramref name="name"/>, running it if needed; null when it is not a table.</summary>
    public async Task<Apache.Arrow.RecordBatch?> GetTableAsync(string name, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => _engine.GetTable(name), CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private RunOutcome RunNow(string code, string sourceName, CancellationToken cancellationToken)
    {
        RunOutcome Outcome(string output, string? display, string? error) => new(code, StyledText.Plain(output), display is null ? null : StyledText.Plain(display), error, null, null, null, null)
        {
            StyledOutput = output,
            StyledDisplay = display,
            Saved = SavedFiles.In(output, _engine.BaseDirectory),
        };

        _output.Start();
        _shown.Clear();
        SinewResult result;
        try
        {
            // RunAsync runs on this worker thread and checks the token between statements, calls and verbs.
            result = _engine.RunAsync(code, sourceName, cancellationToken).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            var (stopped, stoppedPictures) = _output.Stop();
            return Outcome(stopped, null, CancelledMessage) with { Cancelled = true, Pictures = stoppedPictures, ShownPage = PageOf(_shown) };
        }

        var (printed, pictures) = _output.Stop();
        if (!result.Success)
        {
            return Outcome(printed, null, result.Error!.Formatted) with { Pictures = pictures, ShownPage = PageOf(_shown) };
        }

        // The engine draws the run's own value as show does, so the last thing drawn is that value and not a show.
        var own = result.Display is { } drawn && _shown.LastOrDefault() is { } last && last.Text == drawn ? last : null;
        string? shownPage = PageOf(own is null ? _shown : _shown.SkipLast(1));
        if (result.AsTable() is { } table)
        {
            return Outcome(printed, result.Display, null) with { Rows = table.Length, Columns = table.ColumnCount, Pictures = pictures, ShownPage = shownPage };
        }

        // Charts have a PNG and an HTML form, reports only HTML; Render says a value has no such form by throwing.
        byte[]? png = result.Display is null ? null : TryRender(result, OutputFormat.Png);
        string? html = result.Display is null ? null : TryRender(result, OutputFormat.Html) is { } bytes ? System.Text.Encoding.UTF8.GetString(bytes) : null;
        if (png is null && own?.Kind == "picture")
        {
            // A picture a plugin drew as SVG: Plots shows it as the PNGs Sinew draws.
            png = DrawSvg(own);
        }

        // A chart's Display is its kitty picture, which only Plots can show; a report's holds one for each chart in it.
        string? display = png is not null ? ChartLine : result.Display is { } text ? KittyPictures.Extract(text, null) : null;
        return Outcome(printed, display, null) with { Png = png, Html = html, Pictures = pictures, IsPluginValue = own is not null && IsPluginKind(own.Kind), ShownPage = shownPage };
    }

    private byte[]? TryRender(SinewResult result, OutputFormat format)
    {
        try
        {
            return _engine.Render(result, format);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Keeps what the current run prints, and passes each piece on as it comes. Charts that show drew come as
    /// kitty pictures: they are taken out of the text (a line says where they went) and raised as PNGs.
    /// </summary>
    private sealed class StreamingWriter(SessionHost host) : TextWriter
    {
        private readonly System.Text.StringBuilder _run = new();
        private readonly System.Text.StringBuilder _held = new();
        private readonly List<byte[]> _pictures = [];
        private (string Text, byte[] Png)? _expected;

        /// <summary>The next time <paramref name="text"/> is written, <paramref name="png"/> takes its place.</summary>
        public void Expect(string text, byte[] png)
        {
            lock (_run)
            {
                _expected = (text, png);
            }
        }

        public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

        public void Start()
        {
            lock (_run)
            {
                _run.Clear();
                _held.Clear();
                _pictures.Clear();
                _expected = null;
            }
        }

        public (string Text, IReadOnlyList<byte[]> Pictures) Stop()
        {
            string rest;
            lock (_run)
            {
                // A picture cut off by a cancelled run is dropped; any other held text goes out.
                rest = KittyPictures.Extract(_held.ToString(), null, out _);
                _held.Clear();
                _run.Append(rest);
            }

            if (rest.Length > 0)
            {
                host.OutputWritten?.Invoke(rest);
            }

            lock (_run)
            {
                return (_run.ToString(), _pictures.ToList());
            }
        }

        public override void Write(char value) => Write(value.ToString());

        public override void Write(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            string text;
            var found = new List<byte[]>();
            lock (_run)
            {
                if (_expected is { } expected && value.IndexOf(expected.Text, StringComparison.Ordinal) is >= 0 and var at)
                {
                    value = string.Concat(value.AsSpan(0, at), ChartLine, value.AsSpan(at + expected.Text.Length));
                    found.Add(expected.Png);
                    _expected = null;
                }

                _held.Append(value);
                text = KittyPictures.Extract(_held.ToString(), found, out int held);
                string keep = _held.ToString(_held.Length - held, held);
                _held.Clear().Append(keep);
                _run.Append(text);
                _pictures.AddRange(found);
            }

            if (text.Length > 0)
            {
                host.OutputWritten?.Invoke(text);
            }

            foreach (byte[] png in found)
            {
                host.PictureShown?.Invoke(png);
            }
        }

        public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _engine.Dispose();
        _gate.Dispose();
    }
}
