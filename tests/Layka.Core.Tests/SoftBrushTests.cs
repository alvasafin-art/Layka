using Layka.Painting;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Core.Tests;

public class SoftBrushTests
{
    [Theory]
    [InlineData(Editing.Tool.Brush)]
    [InlineData(Editing.Tool.Eraser)]
    public void Large_factory_brush_responds_to_short_moves_during_the_stroke(Editing.Tool tool)
    {
        var erasing = tool == Editing.Tool.Eraser;
        var session = Editing.EditorSession.NewCanvas(760, 740, erasing ? SKColors.Black : SKColors.Transparent);
        session.Tool = tool;
        session.Foreground = SKColors.Black;
        session.Brush = session.Brush with { Size = 600 };
        Assert.True(session.BeginStroke(new(360, 360), out var problem), problem);

        var probe = new SKPointI(637, 360);
        var pixels = session.ActiveLayer!.Pixels!;
        var before = pixels.GetPixel(probe.X, probe.Y).Alpha;
        session.ContinueStroke(new(367, 360));
        var after = pixels.GetPixel(probe.X, probe.Y).Alpha;
        Assert.True(erasing ? after < before : after > before);
        session.ContinueStroke(new(374, 360));
        var latest = pixels.GetPixel(probe.X, probe.Y).Alpha;
        Assert.True(erasing ? latest < after : latest > after);
        session.EndStroke();
        Assert.Equal(latest, session.ActiveLayer!.Pixels!.GetPixel(probe.X, probe.Y).Alpha);
    }

    [Fact]
    public void Soft_single_dab_is_gaussian_like_monotonic_symmetric_and_zero_at_the_rim()
    {
        using var target = Pixels.NewColor(760, 760);
        // Even diameter and half-pixel centre keep every mirrored pair on whole pixels.
        var settings = BrushSettings.PaintDefaults with { Size = 224, Hardness = 0, PressureSize = false };
        using var stroke = new BrushStroke(target, settings, BrushMode.Paint, SKColors.Black);
        using var painted = stroke.Working;
        stroke.AddPoint(new SKPoint(374.5f, 380.5f));
        var center = painted.GetPixel(374, 380).Alpha;
        Assert.Equal(255, center);
        // 1.0 at the centre, about 0.25 at half radius, smoothly approaching zero at R.
        Assert.InRange(painted.GetPixel(374 + 56, 380).Alpha, 51, 64);
        Assert.InRange(painted.GetPixel(374 + 84, 380).Alpha, 8, 15);
        Assert.InRange(painted.GetPixel(374 + 104, 380).Alpha, 1, 4);
        var previous = center;
        for (var dx = 0; dx <= 116; dx++)
        {
            var alpha = painted.GetPixel(374 + dx, 380).Alpha;
            Assert.True(alpha <= previous, $"Falloff must be monotonic at dx={dx}: {alpha} after {previous}");
            previous = alpha;
            Assert.Equal(alpha, painted.GetPixel(748 - (374 + dx), 380).Alpha);
        }
        Assert.Equal(0, painted.GetPixel(374 + 112, 380).Alpha);
        Assert.Equal(0, painted.GetPixel(374 + 116, 380).Alpha);

        using var half = new BrushStroke(target, settings with { Opacity = .5, Size = 600 },
            BrushMode.Paint, SKColors.Black);
        using var large = half.Working;
        half.AddPoint(new SKPoint(380.5f, 380.5f));
        Assert.InRange(large.GetPixel(380, 380).Alpha, 126, 128);
        // A large brush keeps the same shape: half radius is still about a quarter of the dab.
        Assert.InRange(large.GetPixel(380 + 150, 380).Alpha, 25, 33);
        Assert.Equal(0, large.GetPixel(380 + 300, 380).Alpha);
    }

    [Fact]
    public void Hardness_narrows_the_same_smooth_profile_towards_a_hard_edge()
    {
        using var target = Pixels.NewColor(600, 260);
        var halfRadius = new List<int>();
        foreach (var hardness in new[] { 0d, .2, .5, .8, .9, .99, 1 })
        {
            using var stroke = new BrushStroke(target, new BrushSettings
            {
                Size = 224, Hardness = hardness, PressureSize = false
            }, BrushMode.Paint, SKColors.Black);
            using var painted = stroke.Working;
            stroke.AddPoint(new SKPoint(300.5f, 130.5f));
            var center = painted.GetPixel(300, 130).Alpha;
            Assert.Equal(255, center);
            halfRadius.Add(painted.GetPixel(300 + 56, 130).Alpha);
            Assert.True(painted.GetPixel(300 + 108, 130).Alpha <= 255);
        }
        for (var i = 1; i < halfRadius.Count; i++)
            Assert.True(halfRadius[i] >= halfRadius[i - 1],
                $"Harder brushes must not be softer at half radius: {string.Join(", ", halfRadius)}");
        Assert.True(halfRadius[^1] > halfRadius[0] + 100);

        using var hard = new BrushStroke(target, new BrushSettings
            { Size = 224, Hardness = 1, PressureSize = false }, BrushMode.Paint, SKColors.Black);
        using var hardPixels = hard.Working;
        hard.AddPoint(new SKPoint(300.5f, 130.5f));
        // The exact rim of a hard brush is half a pixel covered, not a soft halo.
        Assert.Equal(127, hardPixels.GetPixel(300 + 112, 130).Alpha);
        Assert.Equal(0, hardPixels.GetPixel(300 + 114, 130).Alpha);
    }

    [Theory]
    [InlineData(0.01)]
    [InlineData(0.05)]
    [InlineData(BrushSettings.DefaultStampSpacing)]
    [InlineData(BrushSettings.SoftPresetSpacing)]
    [InlineData(0.25)]
    public void Full_flow_soft_stroke_stays_soft_and_stable_at_any_spacing(double spacing)
    {
        using var target = Pixels.NewColor(600, 260);
        byte[] PaintLine(float flow, double atSpacing)
        {
            using var stroke = new BrushStroke(target, new BrushSettings
            {
                Size = 224, Hardness = 0, Opacity = 1, Flow = flow, PressureSize = false, Spacing = atSpacing
            }, BrushMode.Paint, SKColors.Black);
            using var painted = stroke.Working;
            stroke.AddPoint(new SKPoint(30.5f, 130.5f));
            stroke.AddPoint(new SKPoint(570.5f, 130.5f));
            var row = new byte[113];
            for (var dy = 0; dy < row.Length; dy++) row[dy] = painted.GetPixel(300, 130 + dy).Alpha;
            return row;
        }
        var profile = PaintLine(1, spacing);
        var center = profile[0];
        Assert.True(center >= 235, $"The core of a full-flow stroke stays dense: {center} at spacing {spacing}");
        for (var dy = 1; dy < profile.Length; dy++)
            Assert.True(profile[dy] <= profile[dy - 1], $"The stroke cross-section must fall off monotonically at dy={dy}");
        var half = profile[56];
        Assert.InRange(half / (double)center, .28, .75);
        Assert.True(profile[84] < center * .18, $"The tail stays translucent at 0.75R: {profile[84]} (centre {center})");
        Assert.Equal(0, profile[112]);

        // Flow 0.99 must not jump to a hard or much denser stroke relative to Flow 1.0.
        var nearlyFull = PaintLine(.99f, spacing);
        for (var dy = 0; dy < profile.Length; dy++)
            Assert.InRange(Math.Abs(nearlyFull[dy] - profile[dy]), 0, 4);
        Assert.InRange(nearlyFull[56] / (double)nearlyFull[0], .28, .75);
    }

    [Fact]
    public void Low_flow_builds_up_with_the_same_density_at_tiny_and_soft_default_spacing()
    {
        byte[] PaintLine(double spacing)
        {
            using var target = Pixels.NewColor(600, 260);
            using var stroke = new BrushStroke(target, new BrushSettings
            {
                Size = 224, Hardness = 0, Opacity = 1, Flow = .1, PressureSize = false, Spacing = spacing
            }, BrushMode.Paint, SKColors.Black);
            using var painted = stroke.Working;
            stroke.AddPoint(new SKPoint(30.5f, 130.5f));
            stroke.AddPoint(new SKPoint(570.5f, 130.5f));
            return [painted.GetPixel(300, 130).Alpha, painted.GetPixel(300, 158).Alpha, painted.GetPixel(300, 186).Alpha];
        }
        var tiny = PaintLine(.01);
        var soft = PaintLine(BrushSettings.SoftPresetSpacing);
        for (var i = 0; i < tiny.Length; i++) Assert.InRange(Math.Abs(tiny[i] - soft[i]), 0, 2);
        Assert.InRange(soft[0], 30, 44);
        Assert.True(soft[0] > soft[1] && soft[1] > soft[2] && soft[2] > 0);
    }

    [Fact]
    public void Small_positive_source_over_deposits_still_make_progress_to_full_coverage()
    {
        using var target = Pixels.NewColor(360, 140);
        // A full-flow hard brush at the default paint spacing receives small spacing-normalized
        // doses. Its interior must still reach 255 instead of sticking at 254 from rounding.
        using var hard = new BrushStroke(target, new BrushSettings
        {
            Size = 48, Hardness = 1, Flow = 1, Opacity = 1, PressureSize = false, Spacing = .01
        }, BrushMode.Paint, SKColors.Black);
        using var hardPixels = hard.Working;
        hard.AddPoint(new SKPoint(24.5f, 70.5f));
        hard.AddPoint(new SKPoint(330.5f, 70.5f));
        Assert.Equal(255, hardPixels.GetPixel(160, 70).Alpha);
        Assert.Equal(255, hardPixels.GetPixel(160, 71).Alpha);

        // Low-flow soft dabs at tiny spacing have sub-LSB deposits at their translucent flank.
        // They must accumulate visibly instead of sticking at the first rounded deposit or zero.
        using var soft = new BrushStroke(target, new BrushSettings
        {
            Size = 160, Hardness = 0, Flow = .1, Opacity = 1, PressureSize = false, Spacing = .01
        }, BrushMode.Paint, SKColors.Black);
        using var softPixels = soft.Working;
        soft.AddPoint(new SKPoint(20.5f, 70.5f));
        soft.AddPoint(new SKPoint(320.5f, 70.5f));
        var center = softPixels.GetPixel(160, 70).Alpha;
        var flank = softPixels.GetPixel(160, 110).Alpha; // Half the 80 px radius from the stroke axis.
        Assert.InRange(center, 28, 48);
        Assert.True(flank > 5, $"The low-flow flank must build up: flank {flank}, centre {center}.");
        Assert.True(flank < center, "The half-radius flank must stay softer than the stroke centre.");
    }

    [Fact]
    public void Full_flow_hard_brush_has_no_translucent_tail_at_the_end_of_the_stroke()
    {
        using var target = Pixels.NewColor(420, 140);
        using var stroke = new BrushStroke(target, new BrushSettings
        {
            Size = 100, Hardness = 1, Flow = 1, Opacity = 1, PressureSize = false, Spacing = .01
        }, BrushMode.Paint, SKColors.Black);
        using var painted = stroke.Working;
        stroke.AddPoint(new SKPoint(60.5f, 70.5f));
        stroke.AddPoint(new SKPoint(260.5f, 70.5f));
        // The last raw-flow dab is centred at 260.5 with radius 50, so the stroke reaches
        // x=310. A pixel two pixels inside that rightmost edge must be fully opaque.
        Assert.Equal(255, painted.GetPixel(308, 70).Alpha);
        Assert.Equal(255, painted.GetPixel(309, 70).Alpha);
        // The antialiased outer rim is still allowed to fall off at the geometric edge.
        Assert.InRange(painted.GetPixel(310, 70).Alpha, 1, 254);
        Assert.Equal(0, painted.GetPixel(312, 70).Alpha);
    }

    [Fact]
    public void Soft_stroke_overlapping_edges_build_up_without_a_light_gap()
    {
        using var target = Pixels.NewColor(320, 300);
        using var stroke = new BrushStroke(target, new BrushSettings
        {
            Size = 80, Hardness = 0, Opacity = 1, Flow = 1, PressureSize = false, Spacing = BrushSettings.SoftPresetSpacing
        }, BrushMode.Paint, SKColors.Black);
        using var painted = stroke.Working;
        // A U-shaped pass: the two upright arms are a diameter apart. Their soft
        // flanks overlap in the middle, where neither arm's opaque core reaches.
        stroke.AddPoint(new SKPoint(150, 60));
        stroke.AddPoint(new SKPoint(150, 240));
        stroke.AddPoint(new SKPoint(192, 240));
        stroke.AddPoint(new SKPoint(192, 60));
        var leftEdge = painted.GetPixel(128, 150).Alpha;   // left arm's outer flank only
        var rightEdge = painted.GetPixel(214, 150).Alpha;  // right arm's outer flank only
        var overlap = painted.GetPixel(171, 150).Alpha;    // both translucent flanks
        Assert.InRange(leftEdge, 45, 160);
        Assert.InRange(rightEdge, 40, 150);
        Assert.True(overlap > Math.Max(leftEdge, rightEdge) + 15,
            $"The overlapping soft edges must accumulate: overlap {overlap}, left {leftEdge}, right {rightEdge}");
        Assert.True(overlap < 250, "The overlap test must observe translucent buildup, not a saturated core.");
    }

    [Theory]
    [InlineData(0d, 1d, 120f, true)]
    [InlineData(0d, 1d, 63.5f, false)]
    [InlineData(.25, .99, 24f, true)]
    [InlineData(.6, .62, 120f, true)]
    [InlineData(.85, .23, 24f, false)]
    [InlineData(.5, .4, 8f, true)]
    public void Scalar_and_simd_coverage_match_for_varied_radii_hardness_flow_and_pressure(
        double hardness, double flow, float size, bool pressureFlow)
    {
        using var target = Pixels.NewColor(340, 260);
        var settings = new BrushSettings
        {
            Size = size, Hardness = hardness, Flow = flow, Opacity = .87, PressureFlow = pressureFlow,
            PressureSize = true, MinimumSize = .2, Spacing = .11
        };
        // A mapped clip forces the scalar CoverageAt path with the same pixels eligible.
        using var scalar = new BrushStroke(target, settings, BrushMode.Paint, new SKColor(20, 110, 210))
        {
            ToDocument = SKMatrix.CreateScale(1.0001f, 1.0001f),
            DocumentClip = new SKRectI(-8, -8, 348, 268)
        };
        using var vector = new BrushStroke(target, settings, BrushMode.Paint, new SKColor(20, 110, 210));
        using var scalarPixels = scalar.Working;
        using var vectorPixels = vector.Working;
        (SKPoint P, float Pressure)[] samples =
        [
            (new(67.3f, 93.7f), .45f), (new(122.8f, 101.2f), .82f), (new(191.4f, 146.6f), 1f),
            (new(256.7f, 171.2f), .33f), (new(291.1f, 198.8f), .71f)
        ];
        foreach (var (point, pressure) in samples)
        {
            Assert.Equal(scalar.AddPoint(point, pressure), vector.AddPoint(point, pressure));
            Assert.True(scalar.Touched == vector.Touched);
            Assert.True(scalarPixels.GetPixelSpan().SequenceEqual(vectorPixels.GetPixelSpan()),
                $"Scalar and SIMD disagree at {point} pressure {pressure} (size {size}, hardness {hardness}, flow {flow}).");
        }
        Assert.False(vectorPixels.GetPixelSpan().SequenceEqual(target.GetPixelSpan()));
    }

    [Fact]
    public void Flow_builds_up_without_exceeding_opacity_and_does_not_change_source()
    {
        using var target = Pixels.NewColor(64, 64);
        using var stroke = new BrushStroke(target, new BrushSettings { Size = 20, Hardness = 1, Flow = .1, Opacity = .4 }, BrushMode.Paint, SKColors.White);
        stroke.AddPoint(new SKPoint(20, 20));
        var first = stroke.Working.GetPixel(20, 20).Alpha;
        stroke.AddPoint(new SKPoint(24, 20)); stroke.AddPoint(new SKPoint(20, 20));
        Assert.InRange(first, 8, 12);
        Assert.InRange(stroke.Working.GetPixel(20, 20).Alpha, first + 1, 102);
        Assert.Equal(0, target.GetPixel(20, 20).Alpha);
    }

    [Fact]
    public void Pressure_flow_and_size_are_independent_and_cursor_matches_half_coverage()
    {
        var settings = new BrushSettings { Size = 40, Hardness = 0, PressureSize = false, PressureFlow = true, Flow = .5 };
        using var source = Pixels.NewColor(64, 64);
        using var full = new BrushStroke(source, settings, BrushMode.Paint, SKColors.Black);
        using var light = new BrushStroke(source, settings, BrushMode.Paint, SKColors.Black);
        full.AddPoint(new SKPoint(32, 32), 1); light.AddPoint(new SKPoint(32, 32), .2f);
        Assert.True(light.Working.GetPixel(32, 32).Alpha < full.Working.GetPixel(32, 32).Alpha / 2);
        Assert.Equal(10, settings.CursorRadius(.2));
        Assert.Equal(20, (settings with { FullCursor = true }).CursorRadius(.2));
    }
    [Fact]
    public void Soft_edge_is_monotonic_symmetric_and_original_is_immutable()
    {
        using var original = Pixels.NewColor(100, 100);
        using var stroke = new BrushStroke(original, new BrushSettings { Size = 60, Hardness = .2 }, BrushMode.Paint, SKColors.Black);
        stroke.AddPoint(new SKPoint(50.5f, 50.5f));
        var previous = 255;
        for (var x = 50; x < 85; x++)
        {
            var alpha = stroke.Working.GetPixel(x, 50).Alpha;
            Assert.True(alpha <= previous); previous = alpha;
            Assert.Equal(alpha, stroke.Working.GetPixel(100 - x, 50).Alpha);
        }
        Assert.Equal(0, original.GetPixel(50, 50).Alpha);
    }

    [Fact]
    public void Tiny_subpixel_stamp_changes_smoothly_and_overlaps_do_not_exceed_stroke_opacity()
    {
        using var target = Pixels.NewColor(20, 20);
        using var stroke = new BrushStroke(target, new BrushSettings { Size = 3, Hardness = .1, Opacity = .4, Spacing = .05 }, BrushMode.Paint, SKColors.White);
        stroke.AddPoint(new SKPoint(10.2f, 10.4f)); stroke.AddPoint(new SKPoint(12.4f, 10.6f)); stroke.AddPoint(new SKPoint(10.2f, 10.4f));
        var alphas = Enumerable.Range(0, 20).SelectMany(y => Enumerable.Range(0, 20).Select(x => stroke.Working.GetPixel(x, y).Alpha)).ToArray();
        Assert.InRange(alphas.Max(), 1, 102); Assert.Contains(alphas, value => value is > 0 and < 30);
        Assert.Equal(0, target.GetPixel(10, 10).Alpha);
    }

    [Theory]
    [InlineData(BrushMode.Paint, ColorDepth.Eight)]
    [InlineData(BrushMode.Paint, ColorDepth.Sixteen)]
    [InlineData(BrushMode.Erase, ColorDepth.Eight)]
    [InlineData(BrushMode.Erase, ColorDepth.Sixteen)]
    public void Overlapping_dabs_match_individual_samples_in_both_directions(BrushMode mode, ColorDepth depth)
    {
        using var source = Pixels.NewColor(67, 49, depth);
        source.Erase(new SKColor(20, 60, 100, 180));
        using var selection = Pixels.NewMask(67, 49, 119);
        var settings = new BrushSettings { Size = 32, Spacing = .125, Flow = .22, Hardness = .5 };
        byte[] Paint(bool separate)
        {
            using var stroke = new BrushStroke(source, settings, mode, SKColors.Red)
            { Selection = selection, ToDocument = SKMatrix.CreateTranslation(3.5f, -2.5f) };
            using var result = stroke.Working;
            stroke.AddPoint(new(4, 20));
            if (separate) for (int x = 8; x < 28; x += 4) stroke.AddPoint(new(x, 20));
            stroke.AddPoint(new(28, 20));
            if (separate) for (int x = 24; x > 4; x -= 4) stroke.AddPoint(new(x, 20));
            stroke.AddPoint(new(4, 20));
            return result.GetPixelSpan().ToArray();
        }
        Assert.Equal(Paint(true), Paint(false));
    }

    [Theory]
    [InlineData(BrushMode.Paint)]
    [InlineData(BrushMode.Clone)]
    [InlineData(BrushMode.Blur)]
    public void Painting_a_padded_source_uses_each_bitmaps_own_row_stride(BrushMode mode)
    {
        using var tight = Pixels.NewColor(31, 37);
        using var padded = new SKBitmap();
        Assert.True(padded.TryAllocPixels(tight.Info, tight.RowBytes + 32));
        for (var y = 0; y < tight.Height; y++)
        for (var x = 0; x < tight.Width; x++)
        {
            var color = new SKColor((byte)(x * 6), (byte)(y * 5), 60, 190);
            tight.SetPixel(x, y, color);
            padded.SetPixel(x, y, color);
        }

        byte[] Paint(SKBitmap target)
        {
            using var stroke = new BrushStroke(target, new() { Size = 17 }, mode, SKColors.Green)
            { CloneSource = target, CloneOffset = new(-2, 1), LockTransparency = true };
            using var result = stroke.Working;
            stroke.AddPoint(new(12, 24));
            stroke.AddPoint(new(27, 36));
            return result.GetPixelSpan().ToArray();
        }
        Assert.Equal(Paint(tight), Paint(padded));
    }
}
