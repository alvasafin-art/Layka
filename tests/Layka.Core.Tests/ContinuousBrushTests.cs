using Layka.Editing;
using Layka.Model;
using Layka.Painting;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Core.Tests;

public class ContinuousBrushTests
{
    [Theory]
    [InlineData(.01)]
    [InlineData(.12)]
    [InlineData(.25)]
    public void Round_profile_matches_reference_cross_section(double spacing)
    {
        using var canvas = Pixels.NewColor(960, 480);
        var brush = BrushSettings.PaintDefaults with { Size = 260, Hardness = 0, Spacing = spacing };
        using var stroke = new BrushStroke(canvas, brush, BrushMode.Paint, SKColors.Black);
        using var pixels = stroke.Working;
        stroke.AddPoint(new(230, 240));
        stroke.AddPoint(new(730, 240));
        // Full widths from the supplied black-on-white reference at the
        // matching screen scale. No reference image is needed at runtime.
        foreach (var (level, expected) in new[] { (.95, 78), (.90, 104), (.50, 196), (.10, 300), (.05, 330) })
        {
            var width = Enumerable.Range(0, 480).Count(y => pixels.GetPixel(480, y).Alpha >= 255 * level);
            Assert.InRange(width, expected - 6, expected + 6);
        }
        Assert.Equal(97.5, brush.CursorRadius());
        Assert.Equal(227.5, (brush with { FullCursor = true }).CursorRadius());
    }

    [Theory]
    [InlineData(BrushMode.Paint, ColorDepth.Eight)]
    [InlineData(BrushMode.Erase, ColorDepth.Sixteen)]
    public void Every_short_move_updates_the_tip_and_partitioning_cannot_change_the_end(BrushMode mode, ColorDepth depth)
    {
        using var source = Pixels.NewColor(540, 240, depth);
        source.Erase(SKColors.White);
        var brush = BrushPresets.All[0].Settings with { Size = 120, Spacing = .12 };
        using var whole = new BrushStroke(source, brush, mode, SKColors.Black);
        using var split = new BrushStroke(source, brush, mode, SKColors.Black);
        using var a = whole.Working;
        using var b = split.Working;
        whole.AddPoint(new(120.5f, 120.5f));
        split.AddPoint(new(120.5f, 120.5f));
        whole.AddPoint(new(420.5f, 120.5f));
        for (var x = 121; x <= 420; x++) Assert.False(split.AddPoint(new(x + .5f, 120.5f)).IsEmpty);
        Assert.True(a.GetPixelSpan().SequenceEqual(b.GetPixelSpan()));
    }

    [Fact]
    public void Diagonal_crossing_outside_the_canvas_never_publishes_negative_scanlines()
    {
        using var source = Pixels.NewColor(171, 129);
        using var stroke = new BrushStroke(source, new() { Size = 10 }, BrushMode.Paint, SKColors.Black);
        using var result = stroke.Working;
        stroke.AddPoint(new(-300, -30));
        var damage = stroke.AddPoint(new(500, 160));
        Assert.True(source.Info.Rect.Contains(damage));
        Assert.Equal(255, result.GetPixel(100, 65).Alpha);
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(1d)]
    public void Curved_batches_preserve_caps_turns_and_clipped_tile_edges(double hardness)
    {
        using var source = Pixels.NewColor(351, 266);
        var settings = BrushSettings.PaintDefaults with { Size = 140, Hardness = hardness, Opacity = .85 };
        using var batch = new BrushStroke(source, settings, BrushMode.Paint, SKColors.Red);
        using var split = new BrushStroke(source, settings, BrushMode.Paint, SKColors.Red);
        using var actual = batch.Working;
        using var expected = split.Working;
        batch.AddPoint(new(295, 155));
        split.AddPoint(new(295, 155));
        var path = Enumerable.Range(1, 26).Select(i => new BrushSample(new(295 + 45 * MathF.Sin(.2f * i), 155 + 2 * i))).ToArray();
        batch.AddPoints(path);
        foreach (var step in path) split.AddSample(step);
        var a = actual.GetPixelSpan();
        var b = expected.GetPixelSpan();
        for (int i = 0; i < a.Length; i++) Assert.InRange(Math.Abs(a[i] - b[i]), 0, 1);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(.8, .42)]
    [InlineData(1, .12)]
    [InlineData(0, .99)]
    [InlineData(1, 1)]
    [InlineData(0, 1, true)]
    [InlineData(.8, .42, true)]
    [InlineData(1, .12, true)]
    public void Pressure_and_flow_preserve_the_scalar_profile_at_turns_and_tile_edges(double hardness, double flow, bool pressureFlow = false)
    {
        using var source = Pixels.NewColor(431, 321);
        var brush = BrushSettings.PaintDefaults with { Size = 210, Hardness = hardness, Flow = flow, PressureFlow = pressureFlow };
        using var batch = new BrushStroke(source, brush, BrushMode.Paint, SKColors.Black);
        // A mapped clip spanning the entire image forces per-pixel evaluation
        // without changing which samples fall inside the clip.
        using var scalar = new BrushStroke(source, brush, BrushMode.Paint, SKColors.Black)
        {
            ToDocument = SKMatrix.CreateScale(2, 2),
            DocumentClip = SKRectI.Create(862, 642)
        };
        using var actual = batch.Working;
        using var expected = scalar.Working;
        batch.AddPoint(new(278, 201));
        scalar.AddPoint(new(278, 201));
        var path = Enumerable.Range(1, 64).Select(i => new BrushSample(
            new(278 + 108 * MathF.Sin(.09f * i), 140 + 61 * MathF.Cos(.25f * i)),
            i < 12 ? 1 : .7f + .3f * MathF.Sin(i * .24f))).ToArray();
        foreach (var chunk in path.Chunk(11))
        {
            batch.AddPoints(chunk);
            foreach (var sample in chunk) scalar.AddSample(sample);
            var a = actual.GetPixelSpan();
            var b = expected.GetPixelSpan();
            int maximum = 0;
            for (int i = 3; i < a.Length; i += 4) maximum = Math.Max(maximum, Math.Abs(a[i] - b[i]));
            Assert.InRange(maximum, 0, 1);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Entering_the_canvas_at_low_flow_preserves_exposure_across_batches(bool pressureFlow)
    {
        using var original = Pixels.NewColor(384, 192);
        var settings = BrushSettings.PaintDefaults with
            { Size = 160, Hardness = .8, Flow = .12, PressureFlow = pressureFlow };
        using var batch = new BrushStroke(original, settings, BrushMode.Paint, SKColors.Black);
        using var single = new BrushStroke(original, settings, BrushMode.Paint, SKColors.Black);
        using var actual = batch.Working;
        using var expected = single.Working;
        batch.AddPoint(new(-118, 95));
        single.AddPoint(new(-118, 95));
        var path = Enumerable.Range(1, 128).Select(i =>
            new BrushSample(new(-118 + 4 * i, 95 + 10 * MathF.Sin(.07f * i)), 1 - i / 512f)).ToArray();
        foreach (var chunk in path.Chunk(16)) batch.AddPoints(chunk);
        foreach (var sample in path) single.AddSample(sample);
        var a = actual.GetPixelSpan();
        var b = expected.GetPixelSpan();
        for (int i = 3; i < a.Length; i += 4) Assert.InRange(Math.Abs(a[i] - b[i]), 0, 1);
        Assert.InRange(actual.GetPixel(10, 95).Alpha, 1, 60);
    }

    [Theory]
    [InlineData(.1)]
    [InlineData(.42)]
    public void Small_changes_in_pressure_cannot_switch_off_flow_buildup(double flow)
    {
        byte[] Paint(float jitter)
        {
            using var original = Pixels.NewColor(640, 360);
            using var stroke = new BrushStroke(original, BrushSettings.PaintDefaults with
                { Size = 200, Hardness = 0, Flow = flow }, BrushMode.Paint, SKColors.Black);
            using var pixels = stroke.Working;
            stroke.AddPoint(new(50.5f, 180.5f));
            var path = Enumerable.Range(1, 108).Select(i =>
                new BrushSample(new(50.5f + 5 * i, 180.5f), 1 - (i % 2) * jitter)).ToArray();
            foreach (var batch in path.Chunk(8)) stroke.AddPoints(batch);
            return Enumerable.Range(0, 360).Select(y => pixels.GetPixel(320, y).Alpha).ToArray();
        }
        var steady = Paint(0);
        var varying = Paint(.0001f);
        Assert.InRange(steady.Zip(varying, (a, b) => Math.Abs(a - b)).Max(), 0, 1);
    }

    [Fact]
    public void Tip_profile_is_independent_of_spacing_stamps_and_dynamics()
    {
        var basic = BrushSettings.PaintDefaults with { Size = 100, Hardness = 0 };
        using var reference = BrushStroke.RenderTip(basic, 192);
        foreach (var variant in new[] { basic with { Spacing = .26 }, basic with { Spacing = 1 },
            basic with { PressureFlow = true }, basic with { SpeedSize = .1 }, basic with { SpeedFlow = .2 },
            basic with { TiltSize = 1 }, basic with { StampMode = true }, basic with { Scatter = 0, RotationJitter = .1 } })
        {
            Assert.Equal(basic.CursorRadius(), variant.CursorRadius());
            using var tip = BrushStroke.RenderTip(variant, 192);
            var a = reference.GetPixelSpan();
            var b = tip.GetPixelSpan();
            for (int i = 3; i < a.Length; i += 4) Assert.InRange(Math.Abs(a[i] - b[i]), 0, 1);
        }
        Assert.True((basic with { Spacing = 1 }).Sweeps);
        Assert.True((basic with { PressureFlow = true, SpeedSize = .01 }).Sweeps);
        Assert.False((basic with { StampMode = true }).Sweeps);
    }

    [Fact]
    public void Explicit_stamp_mode_preserves_gaps()
    {
        using var source = Pixels.NewColor(240, 90);
        using var stroke = new BrushStroke(source, new() { Size = 40, Hardness = 1, StampMode = true, Spacing = 2 },
            BrushMode.Paint, SKColors.Black);
        using var result = stroke.Working;
        stroke.AddPoint(new(30, 45));
        stroke.AddPoint(new(190, 45));
        Assert.Equal(255, result.GetPixel(110, 45).Alpha);
        Assert.Equal(0, result.GetPixel(70, 45).Alpha);
    }

    [Theory]
    [InlineData(.8, .42)]
    [InlineData(0, .12)]
    [InlineData(1, 1)]
    public void Pressure_batches_match_individual_samples_across_partial_tiles(double hardness, double flow)
    {
        using var source = Pixels.NewColor(287, 213);
        var settings = BrushSettings.PaintDefaults with
        {
            Size = 121, Hardness = hardness, Flow = flow, PressureSize = true, PressureFlow = true
        };
        using var batched = new BrushStroke(source, settings, BrushMode.Paint, SKColors.Black);
        using var single = new BrushStroke(source, settings, BrushMode.Paint, SKColors.Black);
        using var actual = batched.Working;
        using var expected = single.Working;
        var samples = Enumerable.Range(0, 100).Select(i => new BrushSample(
            new(285.5f - i * 3.25f, 95.25f + 93 * MathF.Sin(i * .072f)), .6f + .4f * MathF.Sin(i * .18f))).ToArray();
        foreach (var run in samples.Chunk(16))
        {
            batched.AddPoints(run);
            foreach (var sample in run) single.AddSample(sample);
            var a = actual.GetPixelSpan();
            var b = expected.GetPixelSpan();
            for (int i = 3; i < a.Length; i += 4) Assert.InRange(Math.Abs(a[i] - b[i]), 0, 1);
        }
    }

    [Fact]
    public void Bounded_input_publishes_the_same_pixels_and_can_commit_before_the_next_dispatch()
    {
        var session = EditorSession.NewCanvas(360, 280, SKColors.Transparent);
        session.Tool = Tool.Brush;
        session.Brush = BrushSettings.PaintDefaults with { Size = 120, Hardness = 0 };
        var original = session.ActiveLayer!.Pixels!;
        var start = new SKPoint(150, 140);
        var path = Enumerable.Range(1, 16).Select(i =>
            new BrushSample(new(150 + 3 * i, 140 + 8 * MathF.Sin(.2f * i)))).ToArray();
        var queue = new System.Collections.Concurrent.BlockingCollection<Action>();
        Assert.True(session.BeginStroke(start, out _, backgroundFrames: true));
        foreach (var sample in path)
            session.QueueBrushSamples([sample], queue.Add, TimeSpan.FromMilliseconds(3));
        Assert.Single(queue);
        queue.Take()();
        if (System.Runtime.Intrinsics.X86.Avx2.IsSupported) Assert.False(session.BrushInputPending);
        session.EndStroke();
        using var reference = new BrushStroke(original, session.Brush, BrushMode.Paint, session.Foreground);
        using var expected = reference.Working;
        reference.AddPoint(start);
        reference.AddPoints(path);
        Assert.True(expected.GetPixelSpan().SequenceEqual(session.ActiveLayer.Pixels!.GetPixelSpan()));
        session.Undo();
        Assert.Same(original, session.ActiveLayer!.Pixels);
        session.ReleaseClosedResources([]);
    }

    [Fact]
    public void Commit_drains_input_without_dispatch_and_stale_callbacks_cannot_publish_after_cancel()
    {
        var session = EditorSession.NewCanvas(500, 220, SKColors.Transparent);
        session.Tool = Tool.Brush;
        session.Brush = BrushPresets.All[0].Settings with { Size = 70 };
        var callbacks = new System.Collections.Concurrent.BlockingCollection<Action>();
        var start = new SKPoint(50, 112);
        var original = session.ActiveLayer!.Pixels!;
        Assert.True(session.BeginStroke(start, out _, backgroundFrames: true));
        session.QueueBrushSamples([new(new(421, 80))], callbacks.Add);
        Assert.True(session.BrushInputPending);
        callbacks.Take()(); // Start the queued worker, then retire it before publication.
        session.CancelStroke();
        Assert.Same(original, session.ActiveLayer.Pixels);
        Assert.True(session.BeginStroke(start, out _, backgroundFrames: true));
        Assert.True(callbacks.TryTake(out var stale, TimeSpan.FromSeconds(5)));
        stale();
        var path = Enumerable.Range(1, 80).Select(i => new BrushSample(new(50 + i * 5, 110 + 50 * MathF.Sin(.1f * i)), .55f + i / 200f)).ToArray();
        session.QueueBrushSamples([path[0]], callbacks.Add);
        callbacks.Take()();
        foreach (var sample in path.Skip(1)) session.QueueBrushSamples([sample], callbacks.Add);
        session.EndStroke();
        Assert.False(session.BrushInputPending);
        Assert.True(callbacks.TryTake(out var late, TimeSpan.FromSeconds(5)));
        late();
        using var reference = new BrushStroke(original, session.Brush, BrushMode.Paint, session.Foreground);
        using var expected = reference.Working;
        reference.AddPoint(start);
        foreach (var sample in path) reference.AddSample(sample);
        Assert.True(expected.GetPixelSpan().SequenceEqual(session.ActiveLayer.Pixels!.GetPixelSpan()));
        Assert.Equal(1, session.History.Count);
        session.Undo();
        Assert.Same(original, session.ActiveLayer!.Pixels);
    }

    [Fact]
    public void Local_capture_freezes_rows_and_resynchronizes_when_switching_to_general_rendering()
    {
        var s = EditorSession.NewCanvas(700, 420, SKColors.White);
        s.Tool = Tool.Brush;
        s.Brush = new() { Size = 48, Hardness = .3 };
        Assert.True(s.BeginStroke(new(190, 180), out _, backgroundFrames: true));
        var view = new RenderView(1, new(140, 140));
        using var target = Pixels.NewColor(120, 100);
        using var frozen = Pixels.Clone(s.ActiveLayer!.Pixels!);
        using (var capture = s.CaptureCanvasRenderFrame(view, [target.Info.Rect], s.Document.Profile)!)
        {
            s.ContinueStroke(new(280, 200));
            Assert.True(capture.CopyNativeViewport(target));
            for (int y = 0; y < target.Height; y++)
                Assert.True(frozen.GetPixelSpan().Slice((y + 140) * frozen.RowBytes + 560, target.RowBytes)
                    .SequenceEqual(target.GetPixelSpan().Slice(y * target.RowBytes, target.RowBytes)));
        }
        using var next = s.CaptureCanvasRenderFrame()!;
        next.Prepare();
        Assert.True(s.ActiveLayer.Pixels!.GetPixelSpan().SequenceEqual(next.Snapshot.ActiveLayer!.Pixels!.GetPixelSpan()));
        s.CancelStroke();
    }
}
