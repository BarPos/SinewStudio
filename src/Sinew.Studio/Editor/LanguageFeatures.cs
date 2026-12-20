using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using Sinew.Studio.Lsp;

namespace Sinew.Studio.Editor;

/// <summary>
/// Connects the editor to <c>sinew lsp</c>: it sends the text as it changes, underlines the problems the
/// server reports, shows completion as you type (or on Ctrl+Space), hover text, and formats on request.
/// </summary>
internal sealed class LanguageFeatures : IAsyncDisposable
{
    private readonly TextEditor _editor;
    private readonly DiagnosticRenderer _renderer = new();
    private readonly SymbolHighlighter _symbols = new();
    private readonly DispatcherTimer _caretTimer;
    private int _symbolRequest;
    private readonly DispatcherTimer _changeTimer;
    private LanguageClient? _client;
    private CompletionWindow? _completion;
    private string? _uri;
    private int _completionRequest;
    private string? _notebookUri;
    private Func<string>? _notebookText;
    private bool _notebookOpen;

    public LanguageFeatures(TextEditor editor, string? uri)
    {
        _editor = editor;
        _uri = uri;
        _editor.TextArea.TextView.BackgroundRenderers.Add(_renderer);
        _editor.TextArea.TextView.BackgroundRenderers.Add(_symbols);
        _caretTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(350), DispatcherPriority.Background, async (_, _) =>
        {
            _caretTimer!.Stop();
            await HighlightAtCaretAsync();
        });
        _editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            if (_symbols.Places.Count > 0)
            {
                ClearHighlight();
            }

            _caretTimer.Stop();
            _caretTimer.Start();
        };
        _changeTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, async (_, _) => await FlushChangesAsync());
        // Each open file has its own document; the editor shows one at a time.
        EventHandler changed = (_, _) =>
        {
            if (_uri is not null)
            {
                _changeTimer.Stop();
                _changeTimer.Start();
            }
        };
        _editor.Document.TextChanged += changed;
        _editor.DocumentChanged += (_, e) =>
        {
            if (e.OldDocument is { } old)
            {
                old.TextChanged -= changed;
            }

            if (e.NewDocument is { } now)
            {
                now.TextChanged += changed;
            }

            ClearHighlight();
        };
        _editor.TextArea.TextEntered += OnTextEntered;
        _editor.TextArea.TextView.PointerHover += OnPointerHover;
        _editor.TextArea.TextView.PointerHoverStopped += (_, _) => ToolTip.SetIsOpen(_editor, false);
        _editor.AddHandler(InputElement.KeyDownEvent, OnKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>Raised on the UI thread with the problems in the open notebook, in the notebook file's lines.</summary>
    public event Action<IReadOnlyList<LspDiagnostic>>? NotebookDiagnostics;

    /// <summary>Raised on the UI thread when the problems in the file change.</summary>
    public event Action? DiagnosticsChanged;

    public IReadOnlyList<EditorDiagnostic> Diagnostics => _renderer.Diagnostics;

    public bool IsConnected => _client is { IsRunning: true };

    /// <summary>Whether the language server can rename, find references and go to definition.</summary>
    public bool CanRename => _client is { IsRunning: true, CanRename: true };

    /// <summary>Whether the completion list is open.</summary>
    public bool IsCompletionOpen => _completion is not null;

    public string? ServerVersion => _client?.ServerVersion;

    /// <summary>Why the language server is not running, when it is not.</summary>
    public string Status { get; private set; } = "starting";

    /// <summary>Starts the language server, if sinew can be found. Studio works without it.</summary>
    public async Task StartAsync(string rootPath)
    {
        string? sinew = SinewLocator.Find();
        if (sinew is null)
        {
            Status = $"sinew was not found next to Studio or on the PATH (set {SinewLocator.Variable} to its path)";
            return;
        }

        try
        {
            _client = await LanguageClient.StartAsync(sinew, rootPath);
            _client.DiagnosticsPublished += OnDiagnostics;
            if (_uri is not null)
            {
                await _client.OpenAsync(_uri, _editor.Text);
            }

            await OpenNotebookOnServerAsync();
            Status = $"sinew lsp {_client.ServerVersion}";
        }
        catch (Exception ex) when (ex is IOException or LspException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _client = null;
            Status = $"the language server did not start: {ex.Message}";
        }
    }

    /// <summary>Whether the editor shows a Sinew script, which the server checks; false for other text files.</summary>
    public bool IsSinewFile => _uri is not null;

    /// <summary>
    /// Tells the server the editor now shows the script at <paramref name="uri"/> (after Save as, Open or switching
    /// tabs), or, with null, a file that is not Sinew: then nothing is sent and no problems are shown.
    /// </summary>
    public async Task ReopenAsync(string? uri)
    {
        string? old = _uri;
        _uri = uri;
        _changeTimer.Stop();
        if (uri is null)
        {
            _renderer.Diagnostics = [];
            _editor.TextArea.TextView.InvalidateLayer(_renderer.Layer);
            DiagnosticsChanged?.Invoke();
        }

        if (_client is { IsRunning: true } client)
        {
            await Quietly(async () =>
            {
                if (old is not null)
                {
                    await client.CloseAsync(old);
                }

                if (uri is not null)
                {
                    await client.OpenAsync(uri, _editor.Text);
                }
            });
        }
    }

    /// <summary>
    /// Checks the notebook at <paramref name="uri"/> as you type. The server reads a <c>.snwnb</c> notebook's code cells
    /// as one program and reports problems in the notebook file's own lines.
    /// </summary>
    public async Task OpenNotebookAsync(string uri, Func<string> text)
    {
        await CloseNotebookAsync();
        _notebookUri = uri;
        _notebookText = text;
        await OpenNotebookOnServerAsync();
    }

    /// <summary>Sends the notebook's latest text.</summary>
    public async Task NotebookChangedAsync()
    {
        if (_notebookOpen && _notebookUri is { } uri && _notebookText is { } text && _client is { IsRunning: true } client)
        {
            await Quietly(() => client.ChangeAsync(uri, text()));
        }
    }

    public async Task CloseNotebookAsync()
    {
        if (_notebookOpen && _notebookUri is { } uri && _client is { IsRunning: true } client)
        {
            await Quietly(() => client.CloseAsync(uri));
        }

        _notebookOpen = false;
        _notebookUri = null;
        _notebookText = null;
    }

    private async Task OpenNotebookOnServerAsync()
    {
        if (!_notebookOpen && _notebookUri is { } uri && _notebookText is { } text && _client is { IsRunning: true } client)
        {
            _notebookOpen = true;
            await Quietly(() => client.OpenAsync(uri, text()));
        }
    }

    public async Task SavedAsync()
    {
        if (_client is { IsRunning: true } client && _uri is { } uri)
        {
            await Quietly(() => client.SaveAsync(uri, _editor.Text));
        }
    }

    /// <summary>Formats the whole file with <c>sinew fmt</c>'s rules. Returns false when nothing changed.</summary>
    public async Task<bool> FormatAsync()
    {
        if (_client is not { IsRunning: true } client || _uri is not { } uri)
        {
            return false;
        }

        await FlushChangesAsync();
        IReadOnlyList<LspTextEdit> edits = [];
        await Quietly(async () => edits = await client.FormatAsync(uri));
        if (edits.Count == 0)
        {
            return false;
        }

        string text = _editor.Text;
        int caret = _editor.CaretOffset;
        _editor.Document.BeginUpdate();
        try
        {
            foreach (var edit in edits.OrderByDescending(e => TextPositions.OffsetOf(text, e.Range.Start)))
            {
                int start = TextPositions.OffsetOf(text, edit.Range.Start);
                int end = TextPositions.OffsetOf(text, edit.Range.End);
                _editor.Document.Replace(start, end - start, edit.NewText);
            }
        }
        finally
        {
            _editor.Document.EndUpdate();
        }

        _editor.CaretOffset = Math.Min(caret, _editor.Document.TextLength);
        return true;
    }

    /// <summary>The places of the name under the cursor that the file binds; empty for anything else.</summary>
    public async Task<IReadOnlyList<SymbolPlace>> PlacesAtCaretAsync()
    {
        if (_client is not { IsRunning: true } client || _uri is not { } uri)
        {
            return [];
        }

        await FlushChangesAsync();
        string text = _editor.Text;
        var position = TextPositions.PositionOf(text, _editor.CaretOffset);
        IReadOnlyList<(LspRange Range, bool IsWrite)> found = [];
        try
        {
            found = await client.HighlightAsync(uri, position);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or LspException or OperationCanceledException)
        {
            // An older sinew has no highlights, and a file that does not parse has none: nothing to mark.
        }

        return [.. found.Select(f => Place(text, f.Range, f.IsWrite)).OrderBy(p => p.Start)];
    }

    /// <summary>Moves the cursor to where the name under it is bound. Returns false when there is no such place.</summary>
    public async Task<bool> GoToDefinitionAsync()
    {
        if (_client is not { IsRunning: true } client || _uri is not { } uri)
        {
            return false;
        }

        await FlushChangesAsync();
        string text = _editor.Text;
        LspRange? range = null;
        await Quietly(async () => range = await client.DefinitionAsync(uri, TextPositions.PositionOf(text, _editor.CaretOffset)));
        if (range is not { } found)
        {
            return false;
        }

        _editor.CaretOffset = TextPositions.OffsetOf(text, found.Start);
        _editor.TextArea.Caret.BringCaretToView();
        return true;
    }

    /// <summary>The name under the cursor that can be renamed; throws <see cref="LspException"/> with the reason when there is none.</summary>
    public async Task<string> RenameTargetAsync()
    {
        if (_client is not { IsRunning: true } client || _uri is not { } uri)
        {
            throw new LspException("Rename needs the language server: " + Status);
        }

        await FlushChangesAsync();
        var (_, name) = await client.PrepareRenameAsync(uri, TextPositions.PositionOf(_editor.Text, _editor.CaretOffset));
        return name;
    }

    /// <summary>
    /// Renames the name under the cursor to <paramref name="newName"/> everywhere in the file, as one undo step.
    /// Returns how many places changed; throws <see cref="LspException"/> with the reason when it cannot.
    /// </summary>
    public async Task<int> RenameAsync(string newName)
    {
        if (_client is not { IsRunning: true } client || _uri is not { } uri)
        {
            throw new LspException("Rename needs the language server: " + Status);
        }

        await FlushChangesAsync();
        string text = _editor.Text;
        int caret = _editor.CaretOffset;
        var edits = await client.RenameAsync(uri, TextPositions.PositionOf(text, caret), newName);
        if (edits.Count == 0)
        {
            return 0;
        }

        int shift = 0;
        _editor.Document.BeginUpdate();
        try
        {
            foreach (var edit in edits.OrderByDescending(e => TextPositions.OffsetOf(text, e.Range.Start)))
            {
                int start = TextPositions.OffsetOf(text, edit.Range.Start);
                int end = TextPositions.OffsetOf(text, edit.Range.End);
                _editor.Document.Replace(start, end - start, edit.NewText);
                if (end <= caret)
                {
                    shift += edit.NewText.Length - (end - start);
                }
            }
        }
        finally
        {
            _editor.Document.EndUpdate();
        }

        _editor.CaretOffset = Math.Clamp(caret + shift, 0, _editor.Document.TextLength);
        ClearHighlight();
        return edits.Count;
    }

    /// <summary>Marks every place of the name under the cursor, after the cursor rests for a moment.</summary>
    internal async Task HighlightAtCaretAsync()
    {
        int request = ++_symbolRequest;
        var places = _uri is null ? [] : await PlacesAtCaretAsync();
        if (request != _symbolRequest)
        {
            return;
        }

        _symbols.Places = places;
        _editor.TextArea.TextView.InvalidateLayer(_symbols.Layer);
    }

    /// <summary>The places marked now, for the smoke test.</summary>
    internal IReadOnlyList<SymbolPlace> Highlighted => _symbols.Places;

    private void ClearHighlight()
    {
        _symbolRequest++;
        _symbols.Places = [];
        _editor.TextArea.TextView.InvalidateLayer(_symbols.Layer);
    }

    private static SymbolPlace Place(string text, LspRange range, bool binding)
    {
        int start = TextPositions.OffsetOf(text, range.Start);
        return new SymbolPlace(start, Math.Max(0, TextPositions.OffsetOf(text, range.End) - start), binding);
    }

    /// <summary>Sends the latest text now instead of waiting for typing to pause.</summary>
    public async Task FlushChangesAsync()
    {
        _changeTimer.Stop();
        if (_client is { IsRunning: true } client && _uri is { } uri)
        {
            try
            {
                await client.ChangeAsync(uri, _editor.Text);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // The server stopped; the editor keeps working without it.
                Status = "the language server stopped";
            }
        }
    }

    private void OnDiagnostics(string uri, IReadOnlyList<LspDiagnostic> diagnostics)
    {
        if (uri == _notebookUri)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (uri == _notebookUri)
                {
                    NotebookDiagnostics?.Invoke(diagnostics);
                }
            });
            return;
        }

        if (uri != _uri)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (uri != _uri)
            {
                return; // the editor moved on to another file meanwhile
            }

            string text = _editor.Text;
            _renderer.Diagnostics = diagnostics
                .Select(d =>
                {
                    int start = TextPositions.OffsetOf(text, d.Range.Start);
                    int end = TextPositions.OffsetOf(text, d.Range.End);
                    return new EditorDiagnostic(start, Math.Max(end - start, 1), d.Severity == LspSeverity.Error, d.Message);
                })
                .Where(d => d.Start <= text.Length)
                .ToList();
            _editor.TextArea.TextView.InvalidateLayer(_renderer.Layer);
            DiagnosticsChanged?.Invoke();
        });
    }

    private async void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (_completion is not null || _uri is null || e.Text is not { Length: 1 } typed)
        {
            return;
        }

        char c = typed[0];
        if (c is '.' or '|' || (char.IsLetter(c) && WordBeforeCaret().Length == 1))
        {
            await ShowCompletionAsync();
        }
    }

    private async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            await ShowCompletionAsync();
        }
    }

    private async Task ShowCompletionAsync()
    {
        if (_client is not { IsRunning: true } client || _uri is null)
        {
            return;
        }

        int request = ++_completionRequest;
        await FlushChangesAsync();
        var position = TextPositions.PositionOf(_editor.Text, _editor.CaretOffset);
        IReadOnlyList<LspCompletion> items;
        try
        {
            items = await client.CompleteAsync(_uri!, position);
        }
        catch (Exception ex) when (ex is IOException or LspException or OperationCanceledException)
        {
            return;
        }

        if (request != _completionRequest || items.Count == 0 || _completion is not null)
        {
            return;
        }

        var window = new CompletionWindow(_editor.TextArea);
        window.StartOffset = _editor.CaretOffset - WordBeforeCaret().Length;
        var ordered = items.OrderBy(i => i.SortText, StringComparer.Ordinal).ToList();
        for (int i = 0; i < ordered.Count; i++)
        {
            window.CompletionList.CompletionData.Add(new CompletionItem(ordered[i], ordered.Count - i));
        }

        window.Closed += (_, _) => _completion = null;
        _completion = window;
        window.Show();
        if (WordBeforeCaret() is { Length: > 0 } word)
        {
            window.CompletionList.SelectItem(word);
        }
    }

    private string WordBeforeCaret()
    {
        int end = _editor.CaretOffset;
        int start = end;
        while (start > 0 && (char.IsLetterOrDigit(_editor.Document.GetCharAt(start - 1)) || _editor.Document.GetCharAt(start - 1) == '_'))
        {
            start--;
        }

        return _editor.Document.GetText(start, end - start);
    }

    private async void OnPointerHover(object? sender, PointerEventArgs e)
    {
        var position = _editor.TextArea.TextView.GetPositionFloor(e.GetPosition(_editor.TextArea.TextView) + _editor.TextArea.TextView.ScrollOffset);
        if (position is null)
        {
            return;
        }

        int offset = _editor.Document.GetOffset(position.Value.Location);
        string? tip = _renderer.At(offset)?.Message;
        if (tip is null && _client is { IsRunning: true } client && _uri is { } uri)
        {
            try
            {
                tip = await client.HoverAsync(uri, TextPositions.PositionOf(_editor.Text, offset));
            }
            catch (Exception ex) when (ex is IOException or LspException or OperationCanceledException)
            {
                tip = null;
            }
        }

        if (!string.IsNullOrWhiteSpace(tip))
        {
            ToolTip.SetTip(_editor, tip);
            ToolTip.SetIsOpen(_editor, true);
        }
    }

    /// <summary>Runs a request to the server; if the server fails or has stopped, the editor carries on without it.</summary>
    private async Task Quietly(Func<Task> request)
    {
        try
        {
            await request();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or LspException or OperationCanceledException)
        {
            Status = $"the language server failed: {ex.Message}";
        }
    }

    public async ValueTask DisposeAsync()
    {
        _changeTimer.Stop();
        if (_client is not null)
        {
            await _client.DisposeAsync();
        }
    }
}
