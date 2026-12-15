using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Sinew.Studio.Editor;

/// <summary>A problem in the editor's text, by offset.</summary>
internal sealed record EditorDiagnostic(int Start, int Length, bool IsError, string Message) : ISegment
{
    public int Offset => Start;

    public int EndOffset => Start + Length;
}

/// <summary>Draws a wavy underline under each error (red) and warning (amber) in the editor.</summary>
internal sealed class DiagnosticRenderer : IBackgroundRenderer
{
    private static readonly IPen ErrorPen = new Pen(new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F)), 1.2);
    private static readonly IPen WarningPen = new Pen(new SolidColorBrush(Color.FromRgb(0xC7, 0x8A, 0x00)), 1.2);

    public IReadOnlyList<EditorDiagnostic> Diagnostics { get; set; } = [];

    public KnownLayer Layer => KnownLayer.Selection;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (Diagnostics.Count == 0 || !textView.VisualLinesValid)
        {
            return;
        }

        foreach (var diagnostic in Diagnostics)
        {
            foreach (Rect rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, diagnostic, false))
            {
                DrawWave(drawingContext, diagnostic.IsError ? ErrorPen : WarningPen, rect.Left, rect.Right, rect.Bottom - 1);
            }
        }
    }

    private static void DrawWave(DrawingContext context, IPen pen, double left, double right, double y)
    {
        const double step = 2.5;
        right = Math.Max(right, left + 2 * step);
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(left, y), false);
            bool up = true;
            for (double x = left + step; x <= right; x += step)
            {
                g.LineTo(new Point(x, up ? y - step : y));
                up = !up;
            }

            g.EndFigure(false);
        }

        context.DrawGeometry(null, pen, geometry);
    }

    /// <summary>The first problem that covers <paramref name="offset"/>, or null.</summary>
    public EditorDiagnostic? At(int offset)
        => Diagnostics.FirstOrDefault(d => offset >= d.Start && offset <= Math.Max(d.EndOffset, d.Start + 1));
}
