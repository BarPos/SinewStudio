using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Sinew.Studio.Editor;

/// <summary>
/// Shows the AI agent's edits as they land in the editor: only the changed part of the text is replaced (one undo
/// step), the new text appears as if typed by a second cursor with an "AI" tag, and the changed part stays tinted for
/// a moment afterwards. Typing, or another file in front, ends the show at once; the text is already in place.
/// </summary>
internal sealed class AgentEdits : DocumentColorizingTransformer, IBackgroundRenderer
{
    /// <summary>How long the typing takes at most, however long the change.</summary>
    public static readonly TimeSpan TypingTime = TimeSpan.FromMilliseconds(900);

    /// <summary>How long the cursor and the tint stay after the typing.</summary>
    public static readonly TimeSpan LingerTime = TimeSpan.FromSeconds(3);

    private static readonly Color AgentColor = Color.FromRgb(0xD9, 0x77, 0x06);

    private readonly TextEditor _editor;
    private readonly DispatcherTimer _timer;
    private TextDocument? _document;
    private TextAnchor? _start;
    private TextAnchor? _end;
    private int _length;
    private DateTime _began;

    public AgentEdits(TextEditor editor)
    {
        _editor = editor;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => Tick());
        editor.TextArea.TextView.BackgroundRenderers.Add(this);
        editor.TextArea.TextView.LineTransformers.Add(this);
        editor.TextArea.TextEntering += (_, _) => Stop();
        editor.DocumentChanged += (_, _) => Stop();
    }

    public KnownLayer Layer => KnownLayer.Selection;

    /// <summary>Whether an edit is on show, for the smoke test.</summary>
    public bool IsShowing => _start is not null;

    /// <summary>Where the agent's cursor is, or -1 when it is not shown.</summary>
    public int CursorOffset => _start is { IsDeleted: false } start && _end is { IsDeleted: false } end ? start.Offset + Math.Min(Revealed, end.Offset - start.Offset) : -1;

    /// <summary>How many characters of the new text are visible yet.</summary>
    private int Revealed
    {
        get
        {
            double share = Math.Clamp((DateTime.UtcNow - _began) / TypingTime, 0, 1);
            return _length == 0 ? 0 : (int)Math.Round(_length * share);
        }
    }

    /// <summary>
    /// Puts <paramref name="text"/> into <paramref name="document"/>, changing only the part that differs, and shows
    /// it being typed when the document is the one in the editor. Returns the changed range in the new text.
    /// </summary>
    public (int Start, int Length) Apply(TextDocument document, string text)
    {
        var (prefix, removed, inserted) = Diff(document.Text, text);
        if (removed == 0 && inserted.Length == 0)
        {
            return (prefix, 0);
        }

        document.Replace(prefix, removed, inserted);
        if (ReferenceEquals(document, _editor.Document))
        {
            Show(prefix, inserted.Length);
        }

        return (prefix, inserted.Length);
    }

    /// <summary>
    /// The one change that turns <paramref name="old"/> into <paramref name="text"/>: what stays the same at both ends
    /// is left out, so only the middle is replaced.
    /// </summary>
    public static (int Start, int Removed, string Inserted) Diff(string old, string text)
    {
        int prefix = 0;
        int most = Math.Min(old.Length, text.Length);
        while (prefix < most && old[prefix] == text[prefix])
        {
            prefix++;
        }

        int suffix = 0;
        while (suffix < most - prefix && old[old.Length - 1 - suffix] == text[text.Length - 1 - suffix])
        {
            suffix++;
        }

        return (prefix, old.Length - prefix - suffix, text.Substring(prefix, text.Length - prefix - suffix));
    }

    /// <summary>Shows the agent typing the <paramref name="length"/> characters at <paramref name="start"/>.</summary>
    public void Show(int start, int length)
    {
        Stop();
        var document = _editor.Document;
        _document = document;
        _start = document.CreateAnchor(start);
        _start.MovementType = AnchorMovementType.BeforeInsertion;
        _end = document.CreateAnchor(start + length);
        _end.MovementType = AnchorMovementType.AfterInsertion;
        _length = length;
        _began = DateTime.UtcNow;
        var location = document.GetLocation(start + length);
        _editor.ScrollTo(location.Line, location.Column);
        _timer.Start();
        Redraw();
    }

    /// <summary>Ends the show; the text stays.</summary>
    public void Stop()
    {
        _timer.Stop();
        if (_start is null)
        {
            return;
        }

        _start = null;
        _end = null;
        _document = null;
        Redraw();
    }

    private void Tick()
    {
        if (DateTime.UtcNow - _began > TypingTime + LingerTime || !ReferenceEquals(_document, _editor.Document))
        {
            Stop();
            return;
        }

        Redraw();
    }

    private void Redraw() => _editor.TextArea.TextView.Redraw();

    // The part not typed yet is drawn invisible, so the new text appears letter by letter.
    protected override void ColorizeLine(DocumentLine line)
    {
        if (_start is not { IsDeleted: false } start || _end is not { IsDeleted: false } end || !ReferenceEquals(_document, CurrentContext.Document))
        {
            return;
        }

        int hiddenFrom = Math.Max(start.Offset + Revealed, line.Offset);
        int hiddenTo = Math.Min(end.Offset, line.EndOffset);
        if (hiddenFrom < hiddenTo)
        {
            ChangeLinePart(hiddenFrom, hiddenTo, element => element.TextRunProperties.SetForegroundBrush(Brushes.Transparent));
        }
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (_start is not { IsDeleted: false } start || _end is not { IsDeleted: false } end || !ReferenceEquals(_document, _editor.Document) || !textView.VisualLinesValid)
        {
            return;
        }

        var since = DateTime.UtcNow - _began;
        double fade = since <= TypingTime ? 1 : Math.Clamp(1 - ((since - TypingTime) / LingerTime), 0, 1);
        int cursor = Math.Min(start.Offset + Revealed, end.Offset);

        // The typed part is tinted, fading out once typing ends.
        if (cursor > start.Offset)
        {
            var builder = new BackgroundGeometryBuilder { AlignToWholePixels = true, CornerRadius = 2 };
            builder.AddSegment(textView, new TextSegment { StartOffset = start.Offset, EndOffset = cursor });
            if (builder.CreateGeometry() is { } geometry)
            {
                drawingContext.DrawGeometry(new SolidColorBrush(AgentColor, 0.18 * fade), null, geometry);
            }
        }

        // The agent's cursor: a bar with a small "AI" tag above it.
        var location = _editor.Document.GetLocation(cursor);
        var position = new TextViewPosition(location);
        var top = textView.GetVisualPosition(position, VisualYPosition.LineTop) - textView.ScrollOffset;
        var bottom = textView.GetVisualPosition(position, VisualYPosition.LineBottom) - textView.ScrollOffset;
        var brush = new SolidColorBrush(AgentColor, Math.Max(fade, 0.35));
        drawingContext.FillRectangle(brush, new Rect(top.X - 1, top.Y, 2, bottom.Y - top.Y));
        var tag = new FormattedText("AI", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(_editor.FontFamily, FontStyle.Normal, FontWeight.Bold), 9, Brushes.White);
        var box = new Rect(top.X - 1, Math.Max(0, top.Y - tag.Height - 1), tag.Width + 6, tag.Height + 1);
        drawingContext.FillRectangle(brush, box, 2);
        drawingContext.DrawText(tag, new Point(box.X + 3, box.Y));
    }
}
