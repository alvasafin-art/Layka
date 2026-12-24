using Layka.Editing;
using Layka.Model;
using SkiaSharp;

namespace Layka.Core.Tests;

public class ObjectInteractionTests
{
    private static Layer Box(EditorSession s, float x, float y) =>
        s.AddImageLayer("Box", TestImages.Solid(40, 40, SKColors.Red), new(x, y), fit: false);

    [Theory]
    [InlineData(true, 100, 300, 197, 200)]
    [InlineData(true, 100, 200, 302, 300)]
    [InlineData(false, 200, 300, 98, 100)]
    public void Spacing_centers_and_extends_a_row_in_either_direction(bool horizontal, int a, int b, int near, int expected)
    {
        var s = EditorSession.NewCanvas(800, 600);
        s.View = new() { SnapToDocumentBounds = false };
        Layer Add(int p) => horizontal ? Box(s, p, 80) : Box(s, 80, p);
        Add(a); Add(b);
        var hidden = Add(near);
        hidden.Visible = false;
        Add(400);
        var edit = s.BeginTransform()!;
        var dx = horizontal ? near - 400 : 0;
        var dy = horizontal ? 0 : near - 400;
        var snap = edit.SnapObjectMove(dx, dy, 6, horizontal);
        Assert.Equal(expected - 400, horizontal ? snap.Dx : snap.Dy);
        Assert.Equal(0, horizontal ? snap.Dy : snap.Dx);
        Assert.Equal(2, snap.Gaps.Length);
        Assert.All(snap.Gaps, line => Assert.Equal(60, SKPoint.Distance(line.From, line.To)));
        var locked = edit.SnapObjectMove(dx, dy, 6, !horizontal);
        Assert.Equal((dx, dy), (locked.Dx, locked.Dy));
        Assert.Empty(locked.Gaps);
        s.View = s.View with { SnapToLayers = false };
        Assert.Empty(edit.SnapObjectMove(dx, dy, 6, horizontal).Gaps);
        s.CancelTransform();
    }

    [Fact]
    public void A_distant_fourth_object_does_not_prevent_extension_or_override_a_closer_guide()
    {
        var s = EditorSession.NewCanvas(800, 600);
        s.View = new() { SnapToDocumentBounds = false };
        Box(s, 100, 100);
        Box(s, 200, 100);
        Box(s, 650, 100);
        Box(s, 400, 100);
        var edit = s.BeginTransform()!;
        var snap = edit.SnapObjectMove(-97, 0, 6, true);
        Assert.Equal(-100, snap.Dx);
        Assert.Equal(2, snap.Gaps.Length);
        s.CancelTransform();
        s.AddGuide(GuideAxis.Vertical, 304);
        var next = s.BeginTransform()!.SnapObjectMove(-97, 0, 6, true);
        Assert.Equal(-96, next.Dx);
        Assert.Equal(304, next.X);
        Assert.Empty(next.Gaps);
        s.CancelTransform();
    }

    [Fact]
    public void Display_size_tracks_a_distorted_corner_and_preserves_the_size_of_a_rotated_box()
    {
        var s = EditorSession.NewCanvas(800, 600);
        Box(s, 300, 200);
        Assert.True(s.BeginFreeTransform());
        s.RotateFreeTransform(30);
        Assert.Equal(new SKSize(40, 40), s.Transform!.DisplaySize);
        s.CancelTransform();
        Assert.True(s.BeginFreeTransform());
        var edit = s.Transform!;
        edit.DistortCorner(2, edit.Corners()[2] + new SKPoint(15, 20));
        Assert.Equal(new SKSize(55, 60), edit.DisplaySize);
        s.EndTransformGesture();
        Assert.Equal(new SKSize(55, 60), s.Transform!.DisplaySize);
        s.CancelTransform();
    }

    [Fact]
    public void Exact_spacing_is_atomic_preserves_first_object_and_respects_position_locks()
    {
        var s = EditorSession.NewCanvas(800, 600);
        var a = Box(s, 120, 100);
        var b = Box(s, 240, 120);
        var c = Box(s, 350, 140);
        s.SelectObjects([b.Id, a.Id], true);
        Assert.Equal(3, s.AlignableObjectCount);
        var before = s.History.CurrentId;
        c.Locks = LayerLocks.Position;
        s.DistributeObjectGaps(true, 12.5f);
        Assert.Equal(before, s.History.CurrentId);
        c.Locks = default;
        s.DistributeObjectGaps(true, 12.5f);
        Assert.Equal(100, a.ControlBounds.Left);
        Assert.Equal(152.5f, b.ControlBounds.Left);
        Assert.Equal(205, c.ControlBounds.Left);
        Assert.Equal(120, c.ControlBounds.Top);
        s.Undo();
        Assert.Equal(before, s.History.CurrentId);
        Assert.Equal(330, s.Document.Find(c.Id)!.ControlBounds.Left);
        s.SelectObjects([a.Id, b.Id], false);
        s.DistributeObjectGaps(false, 0);
        Assert.Equal(120, s.Document.Find(b.Id)!.ControlBounds.Top);
    }

    [Fact]
    public void Spacing_moves_only_the_intended_layout_frame_and_preserves_internal_gaps()
    {
        var s = EditorSession.NewCanvas(800, 600);
        var first = Box(s, 60, 100);
        var a = Box(s, 200, 100);
        var b = Box(s, 200, 160);
        var last = Box(s, 500, 100);
        s.SelectObjects([a.Id, b.Id], false);
        Assert.True(s.CreateAutoLayout(s.ProposeAutoLayout(out _)!));
        var group = s.ActiveLayer!;
        s.SelectObjects([first.Id, group.Id, last.Id], false);
        s.DistributeObjectGaps(true, 20);
        Assert.Equal(100, EditorSession.AlignmentBounds(group).Left, 2);
        Assert.Equal(100, a.ControlBounds.Left, 2);
        Assert.Equal(100, b.ControlBounds.Left, 2);
        Assert.Equal(160, last.ControlBounds.Left, 2);
        Assert.Equal(20, b.ControlBounds.Top - a.ControlBounds.Bottom, 2);
        s.SelectObjects([a.Id, b.Id], false);
        Assert.False(s.CanSetObjectSpacing);
    }

    [Fact]
    public void Layer_via_copy_continues_only_the_current_duplicate_sequence()
    {
        var s = EditorSession.NewCanvas(800, 600);
        var source = Box(s, 100, 100);
        s.LayerViaCopy();
        s.BeginTransform()!.MoveBy(65, -5);
        s.CommitTransform();
        var before = s.History.CurrentId;
        s.LayerViaCopy();
        Assert.Equal(new SKPoint(230, 90), s.ActiveLayer!.ControlTransform.Center);
        s.LayerViaCopy();
        Assert.Equal(new SKPoint(295, 85), s.ActiveLayer!.ControlTransform.Center);
        s.Undo();
        s.Undo();
        Assert.Equal(before, s.History.CurrentId);
        s.LayerViaCopy();
        Assert.Equal(new SKPoint(165, 95), s.ActiveLayer!.ControlTransform.Center);
        s.SelectLayer(source.Id);
        s.LayerViaCopy();
        Assert.Equal(source.Transform, s.ActiveLayer!.Transform);
    }

    [Fact]
    public void Several_nudges_make_one_step_but_transform_again_keeps_the_last_single_edit()
    {
        var s = EditorSession.NewCanvas(800, 600);
        Box(s, 100, 100);
        s.BeginTransform(duplicate: true)!.MoveBy(20, 10);
        s.CommitTransform();
        s.Nudge(2, 0);
        s.Nudge(3, 5);
        Assert.Equal(new SKPoint(125, 115), s.ActiveLayer!.ControlTransform.Center);
        s.LayerViaCopy();
        Assert.Equal(new SKPoint(150, 130), s.ActiveLayer!.ControlTransform.Center);
        s.Nudge(1, 0);
        Assert.True(s.RepeatTransform());
        Assert.Equal(new SKPoint(152, 130), s.ActiveLayer!.ControlTransform.Center);
    }

    [Fact]
    public void Copies_follow_a_custom_pivot_and_repeat_the_rotation()
    {
        var s = EditorSession.NewCanvas(800, 600);
        Box(s, 300, 200);
        s.LayerViaCopy();
        Assert.True(s.BeginFreeTransform());
        s.FreeTransform!.SetPivot(new(200, 200));
        s.RotateFreeTransform(90);
        s.CommitTransform();
        s.LayerViaCopy();
        Assert.InRange(SKPoint.Distance(new(100, 200), s.ActiveLayer!.ControlTransform.Center), 0, .002f);
    }
}
