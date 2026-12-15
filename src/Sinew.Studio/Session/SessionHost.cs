using BarPos.Sinew.Runtime;

namespace Sinew.Studio.Session;

/// <summary>
/// One console session: a Sinew engine that keeps its bindings between runs, like the REPL.
/// Runs go one at a time on a worker thread, so the window never waits for the engine. What a run
/// prints is passed on through <see cref="OutputWritten"/> while it runs, and a run can be cancelled.
/// </summary>
internal sealed class SessionHost : IDisposable
{
    private readonly SinewEngine _engine;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly StreamingWriter _output;
    private bool _disposed;

    public SessionHost(string? baseDirectory = null)
    {
        BaseDirectory = baseDirectory ?? Environment.CurrentDirectory;
        _output = new StreamingWriter(this);
        _engine = SinewEngine.Create(new SinewOptions
        {
            BaseDirectory = BaseDirectory,
            AllowRebinding = true,
            TerminalWidth = 100,
            Output = _output,
        });
    }

    /// <summary>The text a run prints, as it prints it. Raised on the worker thread.</summary>
    public event Action<string>? OutputWritten;

    /// <summary>The message a cancelled run reports as its error.</summary>
    public const string CancelledMessage = "The run was cancelled.";

    /// <summary>The folder relative file names are read from.</summary>
    public string BaseDirectory { get; }

    /// <summary>Runs <paramref name="code"/> in the session and returns what it produced.</summary>
    public async Task<RunOutcome> RunAsync(string code, string sourceName = "<console>", CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => RunNow(code, sourceName, cancellationToken), CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private RunOutcome RunNow(string code, string sourceName, CancellationToken cancellationToken)
    {
        _output.Start();
        SinewResult result;
        try
        {
            // RunAsync runs on this worker thread and checks the token between statements, calls and verbs.
            result = _engine.RunAsync(code, sourceName, cancellationToken).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            return new RunOutcome(code, _output.Stop(), null, CancelledMessage, null, null, null, null) { Cancelled = true };
        }

        string printed = _output.Stop();
        if (!result.Success)
        {
            return new RunOutcome(code, printed, null, result.Error!.Formatted, null, null, null, null);
        }

        if (result.AsTable() is { } table)
        {
            return new RunOutcome(code, printed, result.Display, null, null, null, table.Length, table.ColumnCount);
        }

        byte[]? png = null;
        string? html = null;
        if (result.Display is not null)
        {
            // Only pictures (charts) have a PNG form; Render says so by throwing for anything else.
            try
            {
                png = _engine.Render(result, OutputFormat.Png);
                html = System.Text.Encoding.UTF8.GetString(_engine.Render(result, OutputFormat.Html));
            }
            catch (InvalidOperationException)
            {
                png = null;
                html = null;
            }
        }

        return new RunOutcome(code, printed, result.Display, null, png, html, null, null);
    }

    /// <summary>Keeps what the current run prints, and passes each piece on as it comes.</summary>
    private sealed class StreamingWriter(SessionHost host) : TextWriter
    {
        private readonly System.Text.StringBuilder _run = new();

        public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

        public void Start()
        {
            lock (_run)
            {
                _run.Clear();
            }
        }

        public string Stop()
        {
            lock (_run)
            {
                return _run.ToString();
            }
        }

        public override void Write(char value) => Write(value.ToString());

        public override void Write(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            lock (_run)
            {
                _run.Append(value);
            }

            host.OutputWritten?.Invoke(value);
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
