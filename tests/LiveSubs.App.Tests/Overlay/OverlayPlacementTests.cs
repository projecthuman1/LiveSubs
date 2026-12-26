using LiveSubs.App.Overlay;
using Xunit;

namespace LiveSubs.Tests.Overlay;

public class OverlayPlacementTests
{
    private static readonly MonitorInfo Main = new(@"\\.\DISPLAY1", new PxRect(0, 0, 1920, 1080), true);
    private static readonly MonitorInfo Left = new(@"\\.\DISPLAY2", new PxRect(-2560, -200, 0, 1240), false);

    [Fact]
    public void Picks_the_saved_monitor_then_the_main_one()
    {
        Assert.Equal(Left, OverlayPlacement.Pick([Main, Left], Left.Name));
        Assert.Equal(Main, OverlayPlacement.Pick([Left, Main], @"\\.\DISPLAY9"));
        Assert.Equal(Main, OverlayPlacement.Pick([Left, Main], null));
        Assert.Null(OverlayPlacement.Pick([], null));
    }

    [Fact]
    public void Bottom_of_the_text_stays_when_the_area_gets_taller()
    {
        var small = OverlayPlacement.Area(Main.Bounds, 0.5, 0.9, 800, 150, 12);
        var tall = OverlayPlacement.Area(Main.Bounds, 0.5, 0.9, 800, 260, 12);
        Assert.Equal(972 + 12, small.Bottom);
        Assert.Equal(small.Bottom, tall.Bottom);
        Assert.Equal(960, tall.CenterX);
    }

    [Theory]
    [InlineData(-3, 0.5)]
    [InlineData(1, 1)]
    [InlineData(0, 0)]
    [InlineData(double.NaN, double.PositiveInfinity)]
    public void Any_saved_place_ends_up_fully_on_the_monitor(double x, double bottom)
    {
        foreach (var bounds in new[] { Main.Bounds, Left.Bounds })
            Assert.Equal(bounds, OverlayPlacement.Area(bounds, x, bottom, 1300, 250, 12).Union(bounds));
    }

    [Theory]
    [InlineData(0.41, 0.6)]
    [InlineData(0.5, 0.92)]
    public void A_saved_place_comes_back_on_the_same_pixel(double x, double bottom)
    {
        var area = OverlayPlacement.Area(Left.Bounds, x, bottom, 1301, 251, 18);
        var (savedX, savedBottom) = OverlayPlacement.Fractions(area, Left.Bounds, 18);
        Assert.Equal(area, OverlayPlacement.Area(Left.Bounds, savedX, savedBottom, 1301, 251, 18));
    }

    [Theory]
    [InlineData(1920, 1080, 48.6)]
    [InlineData(1920, 1200, 54)]
    [InlineData(1024, 768, 34.56)]
    [InlineData(1080, 1920, 36.45)]     // upright: about 40 characters in a line, not 17
    public void Text_size_follows_the_height_unless_the_screen_is_upright(int width, int height, double size) =>
        Assert.Equal(size, OverlayPlacement.TextSize(new PxRect(0, 0, width, height), 4.5), 6);

    [Fact]
    public void Main_window_never_starts_above_the_screen()
    {
        // 1920x1080 at 150 %: 760 units are more than the screen is high, and the middle puts the title bar out of reach.
        var laptop = Main with { Work = new PxRect(0, 0, 1920, 1008) };
        Assert.Equal(PxRect.Of(165, 0, 1590, 1008), MainWindowPlacement.Fit(PxRect.Of(165, -66, 1590, 1140), [laptop]));
    }

    [Fact]
    public void Main_window_comes_back_to_the_other_screen_and_only_as_far_as_needed()
    {
        MonitorInfo[] both = [Main with { Work = new PxRect(0, 0, 1920, 1032) }, Left];
        void Stays(PxRect r) => Assert.Equal(r, MainWindowPlacement.Fit(r, both));
        Stays(PxRect.Of(-2400, 100, 1200, 1100));       // larger than the main screen would allow
        Stays(PxRect.Of(-300, 100, 1000, 800));         // over both
        Stays(PxRect.Of(1500, 700, 1000, 800));         // hanging over the edge
        Assert.Equal(PxRect.Of(-2400, -200, 1200, 800), MainWindowPlacement.Fit(PxRect.Of(-2400, -260, 1200, 800), both));
        Assert.Null(MainWindowPlacement.Fit(PxRect.Of(-2400, 100, 1200, 1100), [Main]));     // unplugged: the middle of the main one
    }

    [Fact]
    public void Tool_bar_goes_below_when_there_is_no_room_above_and_never_leaves_the_monitor()
    {
        Assert.Equal(new PxRect(400, 452, 800, 492), OverlayPlacement.Bar(new PxRect(300, 500, 900, 700), Main.Bounds, 400, 40, 8));
        Assert.Equal(new PxRect(400, 208, 800, 248), OverlayPlacement.Bar(new PxRect(300, 0, 900, 200), Main.Bounds, 400, 40, 8));
        Assert.Equal(0, OverlayPlacement.Bar(new PxRect(0, 500, 200, 700), Main.Bounds, 400, 40, 8).Left);
    }
}
