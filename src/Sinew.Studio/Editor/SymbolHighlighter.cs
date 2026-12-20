using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Sinew.Studio.Editor;

/// <summary>A place where the name under the cursor is written: where it is bound, or where it is used.</summary>
internal sealed record SymbolPlace(int Start, int Length, bool IsBinding) : ISegment
{
    public int Offset => Start;

    public int EndOffset => Start + Length;
}

/// <summary>Marks every place of the name under the cursor: a stronger box where it is bound, a light one where it is used.</summary>
internal sealed class SymbolHighlighter : IBackgroundRenderer
{
    private static readonly IBrush UseBrush = new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80));
    private static readonly IBrush BindingBrush = new SolidColorBrush(Color.FromArgb(0x38, 0xE0, 0x8A, 0x1E));
    private static readonly IPen BindingPen = new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0xE0, 0x8A, 0x1E)), 1);

    public IReadOnlyList<SymbolPlace> Places { get; set; } = [];

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (Places.Count < 2 || !textView.VisualLinesValid)
        {
            return; // one place alone is not worth marking
        }

        int length = textView.Document?.TextLength ?? 0;
        foreach (var place in Places.Where(p => p.EndOffset <= length))
        {
            foreach (Rect rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, place, false))
            {
                drawingContext.DrawRectangle(place.IsBinding ? BindingBrush : UseBrush, place.IsBinding ? BindingPen : null, rect, 2, 2);
            }
        }
    }
}
