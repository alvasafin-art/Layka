using Layka.Editing;
using Layka.Model;
using SkiaSharp;

namespace Layka.Core.Tests;

public class TransformPrecisionTests
{
    private static Layer Box(EditorSession s, float x, float y) =>
        s.AddImageLayer("Box", TestImages.Solid(100, 100, SKColors.Red), new SKPoint(x, y), fit: false);

    [Theory]
    [InlineData(45, false, false)]
    [InlineData(30, true, false)]
    [InlineData(-67, true, true)]
    [InlineData(0, true, true)]
    public void Every_source_corner_follows_the_shared_frame(double rotation, bool distorted, bool mirror)
    {
        var s = EditorSession.NewCanvas(800, 600);
        var a = Box(s, 250, 250);
        var b = Box(s, 550, 250);
        a.Transform = a.Transform with { Rotation = rotation, FlipVertical = true,
            Distort = distorted ? [4, 0, 0, 5, 3, -2, 0, 0] : null };
        s.SelectLayer(a.Id, extend: true);
        var edit = s.BeginTransform()!;
        var before = edit.StartFrame;
        var corners = a.Transform.Corners(100, 100);
        var original = a.Transform;
        var pixels = a.Pixels;
        var frame = SKRect.Create(before.Left, before.Top, before.Width + 100, before.Height);
        if (mirror) frame = new(frame.Right, frame.Top, frame.Left, frame.Bottom);
        edit.Set(frame, 0);
        s.CommitTransform();
        var actual = a.Transform.Corners(100, 100);
        for (int i = 0; i < 4; i++)
        {
            var p = corners[i];
            var expected = new SKPoint(frame.Left + (p.X - before.Left) * frame.Width / before.Width, p.Y);
            Assert.InRange(SKPoint.Distance(actual[i], expected), 0, .002f);
        }
        var bounds = SKRect.Union(a.ControlBounds, b.ControlBounds);
        Assert.Equal(frame.Standardized.Left, bounds.Left, 2);
        Assert.Equal(frame.Standardized.Right, bounds.Right, 2);
        Assert.Equal(frame.Height, bounds.Height, 2);
        Assert.Same(pixels, a.Pixels);
        s.Undo();
        Assert.Equal(original, s.Document.Find(a.Id)!.Transform);
    }

    [Fact]
    public void Indexed_snap_uses_late_layers_and_obeys_view_changes_and_exclusions()
    {
        var s = EditorSession.NewCanvas(1000, 800);
        var filler = TestImages.Solid(5, 5, SKColors.Blue);
        for (var i = 0; i < 500; i++) s.Document.Layers.Add(Layer.Raster($"Item {i}", filler, 10, 10));
        var target = Box(s, 729, 500);
        var moving = Box(s, 250, 250);
        s.View = new() { SnapToDocumentBounds = false };
        var edit = s.BeginTransform()!;
        Assert.Null(edit.SnapMove(2, 2, 6).X);
        Assert.Equal(target.ControlBounds.Left, edit.SnapMove(377, 0, 6).X);
        edit.Resize(TransformHandle.Right, new(677, 250), free: true, fromCenter: false, snapTolerance: 6);
        Assert.Equal(679, moving.ControlBounds.Right, 3);
        s.View = s.View with { SnapToLayers = false };
        Assert.Null(edit.SnapMove(377, 0, 6).X);
        s.CancelTransform();
    }

    [Fact]
    public void Full_canvas_background_does_not_restore_disabled_document_snaps()
    {
        var s = EditorSession.NewCanvas(800, 600, SKColors.White);
        s.View = s.View with { SnapToDocumentBounds = false };
        Box(s, 250, 250);
        var edit = s.BeginTransform()!;
        Assert.Null(edit.SnapMove(497, 0, 6).X);
        s.CancelTransform();
        s.AddGuide(GuideAxis.Vertical, 799);
        edit = s.BeginTransform()!;
        Assert.Equal(799, edit.SnapMove(497, 0, 6).X);
        s.CancelTransform();
    }

    [Fact]
    public void Guide_snap_agrees_for_move_resize_and_distortion()
    {
        var s = EditorSession.NewCanvas(800, 600);
        s.AddGuide(GuideAxis.Vertical, 340);
        var layer = Box(s, 250, 250);
        var edit = s.BeginTransform()!;
        Assert.Equal(40, edit.SnapMove(38, 0, 6).Dx);
        edit.Resize(TransformHandle.Right, new(338, 250), free: true, fromCenter: false, snapTolerance: 6);
        Assert.Equal(340, layer.ControlBounds.Right, 3);
        edit.DistortCorner(2, new(338, 325), perspective: false, snapTolerance: 6);
        Assert.Equal(340, edit.Corners()[2].X, 3);
        s.View = s.View with { ShowGuides = false };
        Assert.Null(edit.SnapMove(38, 0, 6).X);
        s.CancelTransform();
    }

    [Fact]
    public void Combined_fields_keep_distances_and_use_one_undo_step()
    {
        var s = EditorSession.NewCanvas(800, 600);
        var a = Box(s, 250, 250);
        var b = Box(s, 550, 250);
        s.SelectLayer(a.Id, extend: true);
        var id = s.History.CurrentId;
        s.SetSelectedControlFrames(t => t with { X = 265 }, together: true);
        Assert.Equal((265d, 565d), (a.Transform.X, b.Transform.X));
        s.SetSelectedControlFrames(t => t with { Width = 200 }, together: true);
        Assert.Equal((265d, 415d), (a.Transform.X, b.Transform.X));
        Assert.Equal(50, b.Transform.Width);
        s.Undo();
        Assert.Equal(565, s.Document.Find(b.Id)!.Transform.X);
        s.Undo();
        Assert.Equal(id, s.History.CurrentId);
    }
}
