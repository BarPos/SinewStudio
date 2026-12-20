using System.Globalization;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Sinew.Studio.Completion;

namespace Sinew.Studio.Editor;

/// <summary>
/// AI code completion in the editor: a grey suggestion after the cursor, asked for when typing pauses (or on
/// Alt+\), accepted with Tab and dismissed with Esc or by typing on. Only the first line shows in place; a longer
/// suggestion says how many lines follow.
/// </summary>
internal sealed class InlineCompletion : IBackgroundRenderer
{
    private readonly TextEditor _editor;
    private readonly Func<(ICompletionProvider? Provider, CompletionSettings Settings)> _source;
    private readonly Func<Task<string>> _names;
    private readonly Func<string> _fileName;
    private readonly Func<bool> _suppressed;
    private readonly DispatcherTimer _timer;
    private CancellationTokenSource? _pending;
    private int _offset = -1;

    public InlineCompletion(TextEditor editor, Func<(ICompletionProvider? Provider, CompletionSettings Settings)> source, Func<Task<string>> names, Func<string> fileName, Func<bool> suppressed)
    {
        _editor = editor;
        _source = source;
        _names = names;
        _fileName = fileName;
        _suppressed = suppressed;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _timer.Tick += async (_, _) =>
        {
            _timer.Stop();
            await RequestAsync(automatic: true);
        };
        editor.TextArea.TextView.BackgroundRenderers.Add(this);
        editor.TextArea.TextEntered += (_, _) =>
        {
            Clear();
            var (provider, settings) = _source();
            if (provider is not null && settings.Automatic)
            {
                _timer.Interval = TimeSpan.FromMilliseconds(settings.DelayMs);
                _timer.Stop();
                _timer.Start();
            }
        };
        editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            if (_editor.CaretOffset != _offset)
            {
                Clear();
            }
        };
        EventHandler changed = (_, _) =>
        {
            if (Suggestion is not null && _editor.CaretOffset != _offset)
            {
                Clear();
            }
        };
        editor.Document.TextChanged += changed;
        editor.DocumentChanged += (_, e) =>
        {
            Clear();
            if (e.OldDocument is { } old)
            {
                old.TextChanged -= changed;
            }

            if (e.NewDocument is { } now)
            {
                now.TextChanged += changed;
            }
        };
        editor.AddHandler(InputElement.KeyDownEvent, OnKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>The suggestion on show, or null.</summary>
    public string? Suggestion { get; private set; }

    /// <summary>Why the last request gave nothing, or null.</summary>
    public string? LastError { get; private set; }

    /// <summary>Raised when a request starts (true) or ends (false), for the status bar.</summary>
    public event Action<bool>? Busy;

    public KnownLayer Layer => KnownLayer.Caret;

    /// <summary>Asks for a suggestion at the cursor now.</summary>
    public async Task RequestAsync(bool automatic = false)
    {
        var (provider, settings) = _source();
        if (provider is null || (automatic && (!WorthAsking() || _suppressed())))
        {
            return;
        }

        _pending?.Cancel();
        var cancel = _pending = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        int offset = _editor.CaretOffset;
        string text = _editor.Text;
        LastError = null;
        Busy?.Invoke(true);
        try
        {
            string names = await _names();
            var request = new CompletionRequest(_fileName(), text[..offset], text[offset..], names);
            string suggestion = await Task.Run(() => provider.CompleteAsync(request, cancel.Token), cancel.Token);
            if (!cancel.IsCancellationRequested && _editor.CaretOffset == offset && _editor.Text == text && suggestion.Length > 0)
            {
                Show(suggestion, offset);
            }
        }
        catch (OperationCanceledException)
        {
            // Typing went on, or it took too long.
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException or System.Text.Json.JsonException or Agents.AcpException)
        {
            LastError = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_pending, cancel))
            {
                _pending = null;
            }

            Busy?.Invoke(false);
        }
    }

    /// <summary>Shows <paramref name="suggestion"/> at <paramref name="offset"/>, for tests and the smoke test.</summary>
    internal void Show(string suggestion, int offset)
    {
        Suggestion = suggestion;
        _offset = offset;
        _editor.TextArea.TextView.InvalidateLayer(Layer);
    }

    /// <summary>Inserts the suggestion at the cursor. Returns false when there was none.</summary>
    public bool Accept()
    {
        if (Suggestion is not { } suggestion || _editor.CaretOffset != _offset)
        {
            return false;
        }

        int offset = _offset;
        Clear();
        _editor.Document.Insert(offset, suggestion);
        _editor.CaretOffset = offset + suggestion.Length;
        return true;
    }

    public void Clear()
    {
        _timer.Stop();
        _pending?.Cancel();
        if (Suggestion is not null)
        {
            Suggestion = null;
            _offset = -1;
            _editor.TextArea.TextView.InvalidateLayer(Layer);
        }
    }

    /// <summary>Only at the end of a line (or before closing brackets and spaces): a suggestion in the middle of text would hide it.</summary>
    private bool WorthAsking()
    {
        var line = _editor.Document.GetLineByOffset(_editor.CaretOffset);
        string rest = _editor.Document.GetText(_editor.CaretOffset, line.EndOffset - _editor.CaretOffset);
        string before = _editor.Document.GetText(line.Offset, _editor.CaretOffset - line.Offset);
        return rest.All(c => c is ' ' or '\t' or ')' or ']' or '}' or '"') && (before.Trim().Length > 0 || line.LineNumber > 1);
    }

    private async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.None && Suggestion is not null && !_suppressed())
        {
            e.Handled = Accept();
        }
        else if (e.Key == Key.Escape && Suggestion is not null)
        {
            Clear();
            e.Handled = true;
        }
        else if (e.Key is Key.OemBackslash or Key.OemPipe && e.KeyModifiers == KeyModifiers.Alt)
        {
            e.Handled = true;
            await RequestAsync();
        }
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (Suggestion is not { } suggestion || _offset < 0 || _offset > _editor.Document.TextLength || !textView.VisualLinesValid)
        {
            return;
        }

        var location = _editor.Document.GetLocation(_offset);
        var top = textView.GetVisualPosition(new TextViewPosition(location), VisualYPosition.LineTop) - textView.ScrollOffset;
        string[] lines = suggestion.Split('\n');
        string shown = lines[0] + (lines.Length > 1 ? $"   ⋯ {lines.Length - 1} more line{(lines.Length == 2 ? "" : "s")} (Tab)" : "");
        var brush = Avalonia.Controls.ResourceNodeExtensions.FindResource(_editor, "StudioMutedBrush") as IBrush ?? Brushes.Gray;
        var formatted = new FormattedText(
            shown,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(_editor.FontFamily, FontStyle.Italic),
            _editor.FontSize,
            brush);
        drawingContext.DrawText(formatted, new Point(top.X, top.Y));
    }
}
