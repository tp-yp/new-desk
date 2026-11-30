using NewDesk.Core;
using Xunit;

namespace NewDesk.Core.Tests;

public class MaximizedFitTests
{
    private static readonly PixelBox Old = new(0, 0, 1920, 1032);

    [Fact]
    public void Maximized_window_follows_a_taller_bar()
    {
        var window = new PixelBox(-8, -8, 1928, 1040); // maximized, with its 8 px invisible frame
        Assert.Equal(new PixelBox(-8, 22, 1928, 1016), MaximizedFit.Refit(window, Old, new PixelBox(0, 30, 1920, 1008)));
    }

    [Fact]
    public void Frameless_maximized_window_fits_exactly()
    {
        Assert.Equal(new PixelBox(0, 0, 1920, 1008), MaximizedFit.Refit(Old, Old, new PixelBox(0, 0, 1920, 1008)));
    }

    [Fact]
    public void Window_that_does_not_fill_the_area_is_left_alone()
    {
        Assert.Null(MaximizedFit.Refit(new PixelBox(100, 100, 900, 700), Old, new PixelBox(0, 0, 1920, 1008)));
    }

    [Fact]
    public void Nothing_to_do_when_the_area_is_the_same()
    {
        Assert.Null(MaximizedFit.Refit(new PixelBox(-8, -8, 1928, 1040), Old, Old));
    }
}
