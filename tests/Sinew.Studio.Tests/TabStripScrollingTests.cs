using Avalonia;
using Sinew.Studio.Views;

namespace Sinew.Studio.Tests;

public sealed class TabStripScrollingTests
{
    [Fact]
    public void A_trackpad_moves_the_tabs_by_its_own_small_steps()
    {
        // A two-finger swipe to the left sends small sideways deltas with some up-down noise.
        Assert.Equal(100 + 0.25 * TabStripScrolling.PixelsPerStep, TabStripScrolling.Scrolled(100, 500, new Vector(-0.25, 0.05)));
        Assert.Equal(100 - 0.25 * TabStripScrolling.PixelsPerStep, TabStripScrolling.Scrolled(100, 500, new Vector(0.25, -0.05)));
    }

    [Fact]
    public void A_wheel_moves_the_tabs_left_when_turned_up_and_stops_at_both_ends()
    {
        Assert.Equal(100 - TabStripScrolling.PixelsPerStep, TabStripScrolling.Scrolled(100, 500, new Vector(0, 1)));
        Assert.Equal(100 + TabStripScrolling.PixelsPerStep, TabStripScrolling.Scrolled(100, 500, new Vector(0, -1)));
        Assert.Equal(0, TabStripScrolling.Scrolled(10, 500, new Vector(0, 3)));
        Assert.Equal(500, TabStripScrolling.Scrolled(490, 500, new Vector(0, -3)));
    }
}
