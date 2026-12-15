using BarPos.Sinew.Runtime;

namespace Sinew.Studio.Session;

/// <summary>
/// One console session: a Sinew engine that keeps its bindings between runs, like the REPL.
/// Runs go one at a time on a worker thread, so the window never waits for the engine.
/// </summary>
internal sealed class SessionHost : IDisposable
{
    private readonly SinewEngine _engine;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    public SessionHost(string? baseDirectory = null)
    {
        BaseDirectory = baseDirectory ?? Environment.CurrentDirectory;
        _engine = SinewEngine.Create(new SinewOptions
        {
            BaseDirectory = BaseDirectory,
            AllowRebinding = true,
            TerminalWidth = 100,
        });
    }

    /// <summary>The folder relative file names are read from.</summary>
    public string BaseDirectory { get; }

    /// <summary>Runs <paramref name="code"/> in the session and returns what it produced.</summary>
    public async Task<RunOutcome> RunAsync(string code, string sourceName = "<console>", CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => RunNow(code, sourceName), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private RunOutcome RunNow(string code, string sourceName)
    {
        SinewResult result = _engine.Run(code, sourceName);
        if (!result.Success)
        {
            return new RunOutcome(code, result.Output, null, result.Error!.Formatted, null, null, null, null);
        }

        if (result.AsTable() is { } table)
        {
            return new RunOutcome(code, result.Output, result.Display, null, null, null, table.Length, table.ColumnCount);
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

        return new RunOutcome(code, result.Output, result.Display, null, png, html, null, null);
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
