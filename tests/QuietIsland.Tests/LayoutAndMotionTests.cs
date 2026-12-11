using QuietIsland.Core;
using Xunit;

namespace QuietIsland.Tests;

public sealed class LayoutAndMotionTests
{
    [Theory]
    [InlineData(0, 0, 1920, 1080, 1.5, 1, 200)]
    [InlineData(-1920, -1080, 1920, 1080, 1.5, 2, 200)]
    [InlineData(1920, 0, 1280, 720, 1, 2, 150)]
    [InlineData(0, 0, 800, 600, 1.25, 2, 200)]
    public void PanelStaysWithinTheSelectedMonitor(int left, int top, int width, int height, double dpi, double scale, double offset)
    {
        var p = OverlayLayout.Calculate(left, top, width, height, dpi, dpi, scale, offset, true);
        Assert.True(p.X >= left && p.Y >= top);
        Assert.True(p.X + p.Width <= left + width);
        Assert.True(p.Y + p.Height <= top + height);
    }

    [Fact]
    public void NotchStartsAtTheMonitorTopAndStaysCenteredWhileMorphing()
    {
        foreach (var (width, height) in new[] { (280d, 52d), (410d, 160d), (744d, 376d) })
        {
            var p = OverlayLayout.CalculateSize(-1920, -1080, 1920, 1080, 1.5, 1.5, 1, 0, width, height);
            Assert.Equal(-1080, p.Y);
            Assert.InRange(Math.Abs(p.X + p.Width / 2d + 960), 0, .5);
        }
    }

    [Fact]
    public void CompactWidthMeasuresBothLinesAndKeepsTheMonitorLimit()
    {
        Assert.True(CompactLayout.Width(350, 120, 25, 700) >= 475);
        Assert.True(CompactLayout.Width(30, 400, 25, 700) >= 525);
        Assert.Equal(700, CompactLayout.Width(10000, 0, 80, 700));
        Assert.InRange(CompactLayout.Width(30, 0, 20, 700), 180, 230);
    }

    [Fact]
    public void SpringKeepsVelocityWhenInterruptedAndSettles()
    {
        var motion = new MotionValue(190) { Target = 744 }; motion.Advance(.07);
        var velocity = motion.Velocity; var value = motion.Value;
        motion.Target = 190;
        Assert.Equal(velocity, motion.Velocity); Assert.Equal(value, motion.Value);
        motion.Advance(.0001);
        Assert.InRange(Math.Abs(motion.Value - value), 0, Math.Abs(velocity) * .0002);
        for (var i = 0; i < 120; i++) motion.Advance(1d / 120);
        Assert.InRange(Math.Abs(motion.Value - 190), 0, .1);
    }

    [Fact]
    public void SpringReachesTheSamePositionAtDifferentRefreshRates()
    {
        var a = new MotionValue(190) { Target = 744 }; var b = new MotionValue(190) { Target = 744 };
        for (var i = 0; i < 60; i++) a.Advance(1d / 60);
        for (var i = 0; i < 144; i++) b.Advance(1d / 144);
        Assert.Equal(a.Value, b.Value, 5);
        Assert.InRange(Math.Abs(a.Value - 744), 0, .01);
    }

    [Theory]
    [InlineData(2, 1, true, false, false)]
    [InlineData(40, 30, true, true, false)]
    [InlineData(40, 30, false, false, false)]
    [InlineData(5, 0, true, false, true)]
    public void OnlyARealPointerMoveStartsAFileDrag(double dx, double dy, bool pressed, bool fromAction, bool expected) =>
        Assert.Equal(expected, InteractionPolicy.ShouldStartDrag(dx, dy, 4, 4, pressed, fromAction));

    [Theory]
    [InlineData(0, -30, false)]
    [InlineData(0, 30, true)]
    [InlineData(100, 30, false)]
    [InlineData(100, -30, true)]
    public void NestedScrollerPassesTheWheelToItsParentAtBothEnds(double offset, double delta, bool expected) =>
        Assert.Equal(expected, InteractionPolicy.CanScroll(offset, 100, delta));

    [Theory]
    [InlineData(false, false, true, false, 3000, false)]
    [InlineData(false, false, false, true, 3000, false)]
    [InlineData(true, false, false, false, 3000, false)]
    [InlineData(false, false, false, false, 200, false)]
    [InlineData(false, false, false, false, 240, true)]
    public void PinPointerPopupOrKeyboardHoldTheIslandOpen(bool pinned, bool pointerInside, bool popupOpen, bool keyboardHold, double elapsedMs, bool expected) =>
        Assert.Equal(expected, OverlayBehavior.ShouldDismiss(true, pinned, pointerInside, popupOpen, keyboardHold, elapsedMs, 220));
}
