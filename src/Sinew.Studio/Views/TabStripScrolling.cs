using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;

namespace Sinew.Studio.Views;

/// <summary>
/// Smooth scrolling for the rows of tabs. Dock turns every wheel event into at least one whole line step, so the
/// many small events a trackpad sends (with both a sideways and an up-down part) make the tabs jump back and forth.
/// This scrolls the row by the event's own size instead, along whichever direction the fingers moved most.
/// </summary>
internal static class TabStripScrolling
{
    /// <summary>Pixels a mouse wheel notch moves the tabs; a trackpad sends fractions of it.</summary>
    internal const double PixelsPerStep = 48;

    /// <summary>Handles wheel events over any tab row in <paramref name="window"/> before Dock and the row see them.</summary>
    public static void Attach(Window window)
        => window.AddHandler(InputElement.PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel, handledEventsToo: false);

    private static void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Source is not Visual source || TabRowScroller(source) is not { } scroller)
        {
            return;
        }

        double width = scroller.Extent.Width - scroller.Viewport.Width;
        if (width <= 0)
        {
            return;
        }

        double offset = Scrolled(scroller.Offset.X, width, e.Delta);
        if (Math.Abs(offset - scroller.Offset.X) > double.Epsilon)
        {
            scroller.Offset = new Vector(offset, scroller.Offset.Y);
        }

        // Handled even at either end, so the row never falls back to Dock's line steps.
        e.Handled = true;
    }

    /// <summary>
    /// The new offset of a row scrolled to <paramref name="offset"/> (at most <paramref name="width"/>) after a
    /// wheel event of <paramref name="delta"/>: sideways movement scrolls sideways, up-down movement scrolls it too
    /// (wheel up or fingers up moves to the left), whichever is larger.
    /// </summary>
    internal static double Scrolled(double offset, double width, Vector delta)
    {
        double step = Math.Abs(delta.X) >= Math.Abs(delta.Y) ? delta.X : delta.Y;
        return Math.Clamp(offset - step * PixelsPerStep, 0, Math.Max(0, width));
    }

    private static ScrollViewer? TabRowScroller(Visual source)
    {
        ScrollViewer? scroller = null;
        for (Visual? visual = source; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is ScrollViewer found && scroller is null)
            {
                scroller = found;
            }

            if (visual is DocumentTabStrip or ToolTabStrip)
            {
                return scroller;
            }

            if (visual is DockControl or Window)
            {
                return null;
            }
        }

        return null;
    }
}
