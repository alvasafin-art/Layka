using Layka.Editing;
using Layka.Model;
using SkiaSharp;

namespace Layka.Core.Tests;

public class FreeTransformTests
{
    private static (EditorSession Session, Layer Layer) Start()
    {
        var s = EditorSession.NewCanvas(800, 600);
        var layer = s.AddImageLayer("Box", TestImages.Solid(100, 100, SKColors.Red), new SKPoint(250, 250), fit: false);
        Assert.True(s.BeginFreeTransform());
        return (s, layer);
    }

    [Fact]
    public void Move_resize_and_rotate_share_one_snapshot_and_redo()
    {
        var (s, layer) = Start();
        var before = layer.Transform;
        var history = s.History.CurrentId;
        s.Transform!.MoveBy(40, 20);
        s.EndTransformGesture();
        s.FreeTransform!.SetAnchor(s.Transform!, 0);
        s.SetTransformSize(200, 50);
        Assert.Equal(new SKPoint(240, 220), s.FreeTransform.Pivot);
        s.RotateFreeTransform(90);
        Assert.Equal(history, s.History.CurrentId);
        var final = layer.Transform;
        Assert.InRange(SKPoint.Distance(new(240, 220), final.FrameCorners()[0]), 0, .001f);
        Assert.Equal((200d, 50d, 90d), (final.Width, final.Height, final.Rotation));
        s.CommitTransform();
        Assert.False(s.IsInteracting);
        s.Undo();
        Assert.Equal(history, s.History.CurrentId);
        Assert.Equal(before, s.ActiveLayer!.Transform);
        s.Redo();
        Assert.Equal(final, s.ActiveLayer!.Transform);
    }

    [Fact]
    public void Reset_preserves_the_content_center_of_a_padded_raster_and_original_pixels()
    {
        var s = EditorSession.NewCanvas(800, 600);
        var pixels = Layka.Rendering.Pixels.NewColor(180, 120);
        using (var canvas = new SKCanvas(pixels))
        using (var paint = new SKPaint { Color = SKColors.Coral })
            canvas.DrawRect(15, 30, 60, 40, paint);
        var layer = s.AddImageLayer("Padded", pixels, new(400, 300), fit: false);
        layer.Transform = layer.Transform with { Width = 360, Height = 240, Rotation = 36, FlipHorizontal = true };
        var center = layer.ControlTransform.Center;
        s.ResetLayerTransform();
        Assert.InRange(SKPoint.Distance(center, layer.ControlTransform.Center), 0, .001f);
        Assert.Equal(60, layer.ControlTransform.Width);
        Assert.Same(pixels, layer.Pixels);
        Assert.False(s.CanResetLayerTransform);
    }

    [Fact]
    public void Scaling_from_an_external_pivot_and_reset_keep_the_expected_centers()
    {
        var (s, layer) = Start();
        var pivot = new SKPoint(100, 250);
        s.FreeTransform!.SetPivot(pivot);
        s.Transform!.Resize(TransformHandle.Right, new(400, 250), free: false, fromCenter: true,
            pointerStart: new(300, 250), pivot: pivot);
        Assert.Equal(150, layer.Transform.Width, 3);
        Assert.Equal(325, layer.Transform.Center.X, 3);
        s.EndTransformGesture();
        s.RotateFreeTransform(90);
        s.CommitTransform();
        var result = layer.Transform;
        Assert.True(s.CanResetLayerTransform);
        s.ResetLayerTransform();
        Assert.Equal(0, layer.Transform.Rotation);
        Assert.Equal(100, layer.Transform.Width);
        Assert.Equal(result.Center, layer.Transform.Center);
        Assert.False(s.CanResetLayerTransform);
        s.Undo();
        Assert.Equal(result, s.ActiveLayer!.Transform);
    }

    [Fact]
    public void Flip_and_skew_can_be_composed_and_cancelled_together()
    {
        var (s, layer) = Start();
        var before = layer.Transform;
        s.FlipFreeTransform(horizontal: true);
        Assert.True(layer.Transform.FlipHorizontal);
        s.Transform!.DistortCorner(0, new(225, 203), perspective: false, snapTolerance: 0, keepConvex: true, skew: true);
        var frame = s.Transform.Corners();
        Assert.InRange(SKPoint.Distance(new(225, 200), frame[0]), 0, .001f);
        Assert.InRange(SKPoint.Distance(new(300, 200), frame[1]), 0, .001f);
        s.CancelTransform();
        Assert.Equal(before, s.ActiveLayer!.Transform);
    }

    [Fact]
    public void External_pivot_and_fifteen_degree_snap_do_not_drift()
    {
        var (s, layer) = Start();
        var pivot = new SKPoint(50, 250);
        s.FreeTransform!.SetPivot(pivot);
        var edit = s.Transform!;
        edit.RotateTo(new(350, 250), new(330, 326), true, pivot);
        s.EndTransformGesture();
        Assert.Equal(15, layer.Transform.Rotation, 4);
        Assert.InRange(SKPoint.Distance(s.FreeTransform.Pivot, pivot), 0, .001f);
        s.SetTransformSize(150, 150);
        s.ResetFreeTransform();
        Assert.Equal(new SKPoint(250, 250), s.ActiveLayer!.Transform.Center);
        Assert.Equal(4, s.FreeTransform!.Anchor);
        s.CancelTransform();
        Assert.False(s.IsInteracting);
        Assert.False(s.CanRepeatTransform);
    }

    [Fact]
    public void Repeated_copies_rotate_around_the_same_external_pivot()
    {
        var (s, layer) = Start();
        var start = layer.Transform.Center;
        s.FreeTransform!.SetPivot(new(350, 250));
        s.RotateFreeTransform(90);
        s.CommitTransform();
        Assert.Equal(new SKPoint(350, 150), layer.Transform.Center);
        foreach (var center in new SKPoint[] { new(450, 250), new(350, 350), start })
        {
            Assert.True(s.RepeatTransform(duplicate: true));
            Assert.InRange(SKPoint.Distance(center, s.ActiveLayer!.Transform.Center), 0, .002f);
            Assert.Equal("Transform Again with Copy", s.History.UndoName);
        }
        Assert.Equal(5, s.Document.Layers.Count);
    }

    [Fact]
    public void Repeat_reuses_relative_motion_and_copy_is_undoable()
    {
        var (s, layer) = Start();
        s.Transform!.MoveBy(40, 15);
        s.EndTransformGesture();
        s.RotateFreeTransform(15);
        s.CommitTransform();
        var count = s.Document.Layers.Count;
        var before = s.History.CurrentId;
        Assert.True(s.RepeatTransform(duplicate: true));
        Assert.Equal(count + 1, s.Document.Layers.Count);
        Assert.NotEqual(layer.Id, s.ActiveLayer!.Id);
        Assert.Equal(30, s.ActiveLayer.Transform.Rotation, 3);
        Assert.InRange(SKPoint.Distance(new(330, 280), s.ActiveLayer.Transform.Center), 0, .002f);
        s.Undo();
        Assert.Equal(before, s.History.CurrentId);
        Assert.Equal(count, s.Document.Layers.Count);
        Assert.True(s.RepeatTransform());
        Assert.Equal(layer.Id, s.ActiveLayer!.Id);
        Assert.Equal(30, s.ActiveLayer.Transform.Rotation, 3);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Warp_and_placement_commit_or_cancel_together(bool keep)
    {
        var (s, layer) = Start();
        var before = s.History.CurrentId;
        var original = layer.Transform;
        var pixels = layer.Pixels;
        s.Transform!.MoveBy(28, 16);
        s.EndTransformGesture();
        var warp = s.BeginWarp();
        warp.MovePoint(5, new(265, 273));
        if (keep)
        {
            s.CommitWarp();
            Assert.NotNull(s.ActiveLayer!.Warp);
            Assert.Equal(original.X + 28, s.ActiveLayer.Transform.X);
            s.Undo();
        }
        else s.CancelWarp();
        Assert.Null(s.FreeTransform);
        Assert.Null(s.WarpEdit);
        Assert.Null(s.Transform);
        Assert.Equal(before, s.History.CurrentId);
        Assert.Same(pixels, s.ActiveLayer!.Pixels);
        Assert.Equal(original, s.ActiveLayer.Transform);
        Assert.Null(s.ActiveLayer.Warp);
    }

    [Fact]
    public void Repeat_on_a_copy_replays_placement_and_mesh_without_changing_the_original()
    {
        var (s, layer) = Start();
        s.Transform!.MoveBy(10, 0);
        s.EndTransformGesture();
        var warp = s.BeginWarp();
        var start = warp.Mesh.Points[5];
        warp.MovePoint(5, new(250, 240));
        var step = warp.Mesh.Points[5] - start;
        s.CommitTransform();
        var history = s.History.CurrentId;
        var source = layer.Warp;
        Assert.True(s.RepeatTransform(duplicate: true));
        Assert.Equal(220, s.ActiveLayer!.Transform.X, 3);
        Assert.Equal(start.X + 2 * step.X, s.ActiveLayer.Warp!.Points[5].X, 5);
        Assert.Same(source, layer.Warp);
        s.Undo();
        Assert.Equal(history, s.History.CurrentId);
        Assert.Equal(source, s.ActiveLayer!.Warp);
    }

    [Fact]
    public void Switching_selection_closes_the_session_without_touching_the_next_layer()
    {
        var (s, layer) = Start();
        var other = s.Document.Layers[0];
        var initial = other.Transform;
        var history = s.History.CurrentId;
        s.RotateFreeTransform(45);
        s.SelectLayer(other.Id);
        Assert.Null(s.FreeTransform);
        Assert.False(s.IsInteracting);
        Assert.Equal(45, layer.Transform.Rotation);
        Assert.Equal(initial, other.Transform);
        s.Undo();
        Assert.Equal(history, s.History.CurrentId);
    }

    [Fact]
    public void Perspective_applies_one_projective_map_to_all_selected_layers_and_rejects_crossed_edges()
    {
        var (s, a) = Start();
        s.CommitTransform();
        var b = s.AddImageLayer("Next", TestImages.Solid(100, 100, SKColors.Blue), new SKPoint(450, 250), fit: false);
        s.SelectLayer(a.Id, extend: true);
        var first = a.Transform;
        var second = b.Transform;
        s.BeginFreeTransform();
        var edit = s.Transform!;
        edit.DistortCorner(0, new(230, 200), perspective: true, snapTolerance: 0, keepConvex: true);
        var corners = edit.Corners();
        Assert.Equal(new SKPoint(470, 200), corners[1]);
        Assert.InRange(SKPoint.Distance(corners[0], a.Transform.FrameCorners()[0]), 0, .002f);
        Assert.InRange(SKPoint.Distance(corners[1], b.Transform.FrameCorners()[1]), 0, .002f);
        s.EndTransformGesture();
        Assert.Equal(corners, s.Transform!.Corners());
        s.Transform.DistortCorner(0, new(510, 400), perspective: false, snapTolerance: 0, keepConvex: true);
        Assert.Equal(corners, s.Transform.Corners());
        s.CancelTransform();
        Assert.Equal(first, s.Document.Find(a.Id)!.Transform);
        Assert.Equal(second, s.Document.Find(b.Id)!.Transform);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Live_style_scaling_is_opt_in_and_applied_once(bool scale)
    {
        var s = EditorSession.NewCanvas(800, 600);
        var layer = s.AddShape(new(ShapeKind.RoundedRectangle, (uint)SKColors.Red, 8)
            { Stroke = (uint)SKColors.Blue, StrokeWidth = 4 }, SKRect.Create(100, 100, 100, 100));
        layer.Effects = new() { Shadow = new() { Enabled = true, Distance = 10, Blur = 6 } };
        s.BeginFreeTransform();
        s.FreeTransform!.ScaleStyles = scale;
        s.SetTransformSize(150, 150);
        s.SetTransformSize(200, 200);
        s.CommitTransform();
        Assert.Equal(scale ? 16 : 8, layer.Shape!.CornerRadius);
        Assert.Equal(scale ? 8 : 4, layer.Shape.StrokeWidth);
        Assert.Equal(scale ? 20 : 10, layer.Effects!.Shadow!.Distance);
        s.Undo();
        Assert.Equal(8, s.ActiveLayer!.Shape!.CornerRadius);
    }
}
