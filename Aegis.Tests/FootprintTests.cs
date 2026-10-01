using Aegis.Core.Airglass;
using Xunit;

namespace Aegis.Tests;

public class FootprintTests
{
    // A 2560x1440 display, the window filling all of it.
    private const double L = 0, T = 0, W = 2560, H = 1440;
    private static bool At(double x, double y, double scale = 1) => Footprint.Contains(L, T, W, H, scale, x, y);

    [Fact]
    public void The_middle_of_the_projection_is_a_hit() => Assert.True(At(1280, 700));

    [Fact]
    public void A_fullscreen_window_does_not_claim_the_whole_screen()
    {
        // The regression this exists to prevent: with a window-rect test these were all "on the hologram",
        // so dwell-clicks and window grabs stopped working everywhere once it went fullscreen.
        Assert.False(At(40, 40));
        Assert.False(At(2500, 1400));
        Assert.False(At(1280, 60));
        Assert.False(At(200, 720));
    }

    [Fact]
    public void Scaling_the_model_up_grows_the_grab_target()
    {
        var x = 1280 + 1440 * Footprint.HalfOfShortSide * 1.5;   // outside at 1x, inside at 2x
        Assert.False(At(x, 700));
        Assert.True(At(x, 700, scale: 2));
    }

    [Fact]
    public void Scaling_it_down_shrinks_the_grab_target()
    {
        var x = 1280 + 1440 * Footprint.HalfOfShortSide * 0.6;
        Assert.True(At(x, 700));
        Assert.False(At(x, 700, scale: 0.25));
    }

    [Fact]
    public void The_box_sits_a_little_above_centre()
    {
        var rise = H * Footprint.RiseOfHeight;
        var half = H * Footprint.HalfOfShortSide;
        Assert.True(At(1280, H / 2 - rise - half + 1));    // just inside the top edge
        Assert.False(At(1280, H / 2 - rise + half + 1));   // just past the bottom edge
    }

    [Fact]
    public void It_follows_the_window_onto_a_second_display()
    {
        // Wall display hanging off to the right: the same point is a hit there, a miss on the main screen.
        Assert.True(Footprint.Contains(2560, 0, 1920, 1080, 1, 2560 + 960, 500));
        Assert.False(Footprint.Contains(0, 0, 2560, 1440, 1, 2560 + 960, 500));
    }

    [Fact]
    public void A_window_with_no_size_yet_is_never_a_hit() => Assert.False(Footprint.Contains(0, 0, 0, 0, 1, 0, 0));
}
