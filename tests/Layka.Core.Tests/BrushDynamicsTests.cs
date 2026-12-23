using Layka.Editing;
using Layka.Model;
using Layka.Painting;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Core.Tests;

public class BrushDynamicsTests
{
    [Fact]
    public void Customized_pressure_has_no_overshoot_and_flow_is_independent_of_size()
    {
        var curve = new BrushResponse(.75, .45, .45);
        for (var i = 0; i < 1000; i++)
        {
            var a = curve.Point(i / 250);
            var b = curve.Point(i / 250 + 1);
            Assert.InRange(curve.Evaluate(i / 1000d), Math.Min(a, b) - 1e-10, Math.Max(a, b) + 1e-10);
        }
        using var source = Pixels.NewColor(40, 40);
        using var stroke = new BrushStroke(source, new BrushSettings { Size = 30, MinimumSize = 0,
            SizeResponse = curve, PressureFlow = true, FlowResponse = new(.2, .3, .4), Hardness = 1 },
            BrushMode.Paint, SKColors.Black);
        using var result = stroke.Working;
        stroke.AddPoint(new(20, 20), .25f);
        Assert.InRange(result.GetPixel(28, 20).Alpha, 50, 52);
        Assert.Equal(0, result.GetPixel(33, 20).Alpha);
    }

    [Theory]
    [InlineData(BrushCombine.Multiply, 255, 0)]
    [InlineData(BrushCombine.Cutout, 0, 255)]
    [InlineData(BrushCombine.Darken, 255, 0)]
    public void Second_tip_can_cut_or_intersect_the_first(BrushCombine mode, int left, int right)
    {
        using var source = Pixels.NewColor(40, 40);
        using var stroke = new BrushStroke(source, new BrushSettings { Size = 32, Hardness = 1,
            Secondary = new(2, 2, [255, 0, 255, 0]), Combine = mode }, BrushMode.Paint, SKColors.Black);
        using var result = stroke.Working;
        stroke.AddPoint(new(20, 20));
        Assert.Equal(left, result.GetPixel(10, 20).Alpha);
        Assert.Equal(right, result.GetPixel(29, 20).Alpha);
    }

    [Theory]
    [InlineData(ColorDepth.Eight)]
    [InlineData(ColorDepth.Sixteen)]
    public void Wet_brush_carries_color_while_obeying_selection_alpha_lock_and_opacity(ColorDepth depth)
    {
        using var source = Pixels.NewColor(90, 40, depth);
        using (var canvas = new SKCanvas(source))
        using (var paint = new SKPaint { Color = SKColors.Red })
            canvas.DrawRect(0, 0, 32, 40, paint);
        var brush = new BrushSettings { Size = 18, Pickup = 1, Hardness = 1, Opacity = .5 };
        using var selection = Pixels.NewMask(90, 40, 255);
        selection.GetPixelSpan()[20 * selection.RowBytes + 51] = 0;
        foreach (var locked in new[] { true, false })
        {
            using var stroke = new BrushStroke(source, brush, BrushMode.Paint, SKColors.Blue)
                { LockTransparency = locked, Selection = selection };
            using var result = stroke.Working;
            stroke.AddPoint(new(15, 20));
            stroke.AddPoint(new(72, 20));
            Assert.Equal(0, result.GetPixel(51, 20).Alpha);
            if (locked) Assert.Equal(0, result.GetPixel(50, 20).Alpha);
            else
            {
                var pixel = result.GetPixel(50, 20);
                Assert.InRange(pixel.Alpha, 127, 128);
                Assert.InRange(pixel.Red, 250, 255);
                Assert.Equal(0, pixel.Blue);
            }
        }
    }

    [Fact]
    public void Speed_reduces_width_with_matching_device_timestamps()
    {
        using var source = Pixels.NewColor(120, 60);
        byte Edge(double time)
        {
            using var stroke = new BrushStroke(source, new BrushSettings { Size = 40, Hardness = 1, SpeedSize = 1 },
                BrushMode.Paint, SKColors.Red);
            using var result = stroke.Working;
            stroke.AddSample(new(new(10, 30), Time: 1));
            stroke.AddSample(new(new(100, 30), Time: time));
            return result.GetPixel(82, 39).Alpha;
        }
        Assert.Equal(0, Edge(5));
        Assert.Equal(255, Edge(100));
    }

    [Fact]
    public void Adaptive_stabilizer_damps_jitter_without_a_dead_zone_and_bounds_fast_lag()
    {
        var settings = BrushSettings.PaintDefaults with { Smoothing = 80 };
        var input = new BrushInput(new(new(100, 100)));
        Assert.True(input.Move(new(new(101, 100), Time: 8), settings, 1));
        Assert.InRange(input.Current.Position.X, 100.001f, 100.4f);
        Assert.True(input.Move(new(new(230, 100), Time: 16), settings, 1));
        Assert.InRange(input.Current.Position.X, 224, 230);
        var zoomed = new BrushInput(new(new(10, 10)));
        zoomed.Move(new(new(10.1f, 10), Time: 8), settings, 10);
        zoomed.Move(new(new(23, 10), Time: 16), settings, 10);
        Assert.Equal(input.Current.Position.X, zoomed.Current.Position.X * 10, 3);
    }

    [Fact]
    public void Mask_extraction_trims_selection_and_respects_coverage_and_transparency()
    {
        using var image = Pixels.NewColor(40, 40, ColorDepth.Sixteen);
        image.Erase(SKColors.Black);
        using var selection = Pixels.NewMask(40, 40, 0);
        selection.GetPixelSpan()[15 * selection.RowBytes + 20] = 127;
        selection.GetPixelSpan()[15 * selection.RowBytes + 21] = 255;
        var mask = BrushMask.FromPixels(image, selection);
        Assert.Equal(2, mask.Width);
        Assert.Equal(1, mask.Height);
        Assert.Equal(new byte[] { 127, 255 }, mask.Samples.ToArray());
    }

    [Fact]
    public void Rotated_sample_preserves_corners_and_grain_is_fixed_in_document_space()
    {
        using var image = Pixels.NewMask(100, 100, 0);
        var tip = new BrushMask(2, 2, [255, 255, 255, 255]);
        var settings = new BrushSettings { Size = 40, Angle = 45, Tip = tip, Grain = new(2, 1, [0, 255]), GrainDepth = 1 };
        using var stroke = new BrushStroke(image, settings, BrushMode.Paint, SKColors.White);
        using var working = stroke.Working;
        stroke.AddPoint(new(50, 50));
        Assert.Equal(255, working.GetPixelSpan()[50 * working.RowBytes + 75]);
        Assert.Equal(0, working.GetPixelSpan()[50 * working.RowBytes + 74]);
        stroke.AddPoint(new(51, 50));
        Assert.Equal(0, working.GetPixelSpan()[50 * working.RowBytes + 74]);
    }

    [Theory]
    [InlineData(ColorDepth.Eight, BrushOrientation.Tilt)]
    [InlineData(ColorDepth.Sixteen, BrushOrientation.Twist)]
    [InlineData(ColorDepth.Eight, BrushOrientation.Direction)]
    public void Batched_pen_input_preserves_dab_transforms_seed_endpoints_and_undo(ColorDepth depth, BrushOrientation orientation)
    {
        var a = EditorSession.NewCanvas(512, 420, SKColors.Transparent, depth);
        var b = EditorSession.NewCanvas(512, 420, SKColors.Transparent, depth);
        var brush = BrushPresets.All[5].Settings with { Orientation = orientation, TiltSize = .4, Scatter = .07,
            Secondary = new(2, 2, [100, 255, 170, 20]), SpeedSize = .5, SpeedFlow = .6,
            Size = 135, SizeJitter = .2, RotationJitter = 8, PressureSmoothing = .35, Smoothing = 54 };
        var start = new SKPoint(110, 100);
        foreach (var session in new[] { a, b })
        {
            session.Brush = brush;
            Assert.True(session.BeginStroke(start, out var error, mode: BrushMode.Paint, seed: 71,
                pen: new(start, .3f, 30, 45, 358, 20)), error);
        }
        BrushSample[] points = [new(new(210, 130), .6f, 60, 0, 2, 25), new(new(320, 290), .95f, 0, 42, 90, 40),
            new(new(380, 200), .6f, -35, 20, 160, 48), new(new(379, 201), .2f, -35, 15, 162, 55)];
        foreach (var p in points) a.ContinueBrushSample(p);
        b.ContinueBrushSamples(points);
        a.EndStroke();
        b.EndStroke();
        Assert.Equal(points[^1].Position, b.LastStrokeEnd);
        var result = b.ActiveLayer!.Pixels!;
        Assert.True(result.GetPixelSpan().SequenceEqual(a.ActiveLayer!.Pixels!.GetPixelSpan()));
        b.Undo();
        Assert.False(result.GetPixelSpan().SequenceEqual(b.ActiveLayer.Pixels!.GetPixelSpan()));
        b.Redo();
        Assert.Same(result, b.ActiveLayer.Pixels);
    }

    [Theory]
    [InlineData(ColorDepth.Eight)]
    [InlineData(ColorDepth.Sixteen)]
    public void Wet_tablet_packet_keeps_deposit_order_and_notifies_the_viewport_once(ColorDepth depth)
    {
        var a = EditorSession.NewCanvas(320, 200, SKColors.Coral, depth);
        var b = EditorSession.NewCanvas(320, 200, SKColors.Coral, depth);
        var brush = BrushPresets.All.Single(p => p.Name == "Gouache").Settings;
        foreach (var session in new[] { a, b })
        {
            session.Brush = brush;
            session.Foreground = SKColors.DarkCyan;
            Assert.True(session.BeginStroke(new(50, 100), out var error, mode: BrushMode.Paint), error);
        }
        var path = Enumerable.Range(1, 28).Select(i => new BrushSample(
            new(50 + i * 6, 100 + 30 * MathF.Sin(i * .34f)), .25f + i * .02f, Time: 4 * i)).ToArray();
        var updates = 0;
        b.ViewportInvalidated += (_, _) => updates++;
        foreach (var point in path) a.ContinueBrushSample(point);
        b.ContinueBrushSamples(path);
        Assert.Equal(1, updates);
        Assert.True(a.ActiveLayer!.Pixels!.GetPixelSpan().SequenceEqual(b.ActiveLayer!.Pixels!.GetPixelSpan()));
        a.EndStroke();
        b.EndStroke();
        Assert.True(a.ActiveLayer.Pixels.GetPixelSpan().SequenceEqual(b.ActiveLayer.Pixels.GetPixelSpan()));
    }

    [Fact]
    public void Tilt_and_twist_change_shape_while_mouse_keeps_nominal_size()
    {
        using var image = Pixels.NewColor(120, 120);
        using var stroke = new BrushStroke(image, new BrushSettings { Size = 40, Roundness = .2, Hardness = 1,
            TiltSize = 1, Orientation = BrushOrientation.Twist }, BrushMode.Paint, SKColors.Black);
        using var pixels = stroke.Working;
        stroke.AddSample(new(new(60, 60), 1, 65, 0, 90));
        Assert.Equal(255, pixels.GetPixel(60, 93).Alpha);
        Assert.Equal(0, pixels.GetPixel(73, 60).Alpha);
    }
}
