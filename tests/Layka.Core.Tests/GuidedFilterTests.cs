// Ported from Lolly (github.com/lolly-tools/lolly, shells/web/src/lib/matter.test.ts and matte-models.test.ts at 12b26ff), MPL-2.0, used under the MIT licence by permission of Andy Fitzsimon, 2026-09-30.
using Layka.Rendering;
using Layka.Vision;
using SkiaSharp;

namespace Layka.Core.Tests;

public class GuidedFilterTests
{
    [Fact]
    public void The_box_filter_averages_over_clipped_windows_and_resampling_keeps_a_constant_field()
    {
        var field = new float[5 * 5];
        field[12] = 25f; // One bright pixel in the middle.
        var box = GuidedFilter.Box(field, 5, 5, 1);
        Assert.Equal(25f / 9, box[12], 1e-5f);
        Assert.Equal(25f / 9, box[6], 1e-5f);  // Diagonal neighbour: a full 3×3 window that holds the pixel.
        Assert.Equal(0f, box[0]);              // The corner window (2×2) does not reach it.
        var constant = Enumerable.Repeat(0.7f, 9).ToArray();
        Assert.All(GuidedFilter.Box(constant, 3, 3, 1), v => Assert.Equal(0.7f, v, 1e-6f));
        Assert.All(GuidedFilter.Resample(constant, 3, 3, 10, 7), v => Assert.Equal(0.7f, v, 1e-6f));
        Assert.Same(constant, GuidedFilter.Resample(constant, 3, 3, 3, 3));
    }

    [Fact]
    public void Upsampling_follows_the_pictures_edge_instead_of_blurring_the_mattes()
    {
        // A dark left half and a bright right half meeting at x = 130 of 200; the coarse matte is a blurry version
        // of the same split on a 10-wide grid. The result must change sides where the picture does, within a pixel
        // or two, not over the dozen pixels a plain scale-up would smear it across.
        using var guide = Pixels.NewColor(200, 100);
        for (var y = 0; y < 100; y++) for (var x = 0; x < 200; x++) guide.SetPixel(x, y, x < 130 ? new SKColor(30, 30, 30) : new SKColor(230, 230, 230));
        var coarse = new float[10 * 5];
        for (var y = 0; y < 5; y++) for (var x = 0; x < 10; x++) coarse[y * 10 + x] = x < 6 ? 0.1f : x == 6 ? 0.5f : 0.95f;
        using var matte = GuidedFilter.Upsample(coarse, 10, 5, guide);
        Assert.Equal((200, 100), (matte.Width, matte.Height));
        var row = Enumerable.Range(0, 200).Select(x => (int)matte.GetPixel(x, 50).Alpha).ToArray();
        Assert.True(row[120] < 60, $"left of the edge: {row[120]}");
        Assert.True(row[140] > 190, $"right of the edge: {row[140]}");
        Assert.True(row[131] - row[128] > 100, $"the step is sharp: {row[128]} to {row[131]}");
    }

    [Fact]
    public void Transparent_pixels_are_backdrop_whatever_the_matte_says()
    {
        using var guide = Pixels.NewColor(40, 40);
        for (var y = 0; y < 40; y++) for (var x = 0; x < 40; x++) if (x >= 20) guide.SetPixel(x, y, SKColors.White);
        var coarse = Enumerable.Repeat(1f, 4 * 4).ToArray();
        using var matte = GuidedFilter.Upsample(coarse, 4, 4, guide);
        Assert.Equal(0, matte.GetPixel(5, 20).Alpha);
        Assert.True(matte.GetPixel(35, 20).Alpha > 240);
    }

}
