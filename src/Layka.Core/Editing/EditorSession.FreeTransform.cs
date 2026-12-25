using Layka.Model;
using SkiaSharp;

namespace Layka.Editing;

/// <summary>A Ctrl+T operation owns one history snapshot. Each gesture starts from the last preview.</summary>
public sealed class FreeTransformSession
{
    internal TransformEdit Initial { get; }
    internal bool WarpChanged { get; set; }
    internal bool OnlyLayoutMoves { get; private set; } = true;
    internal bool UsedFixedPivot { get; private set; }
    internal WarpMesh? OriginalWarp { get; }
    public bool ScaleStyles
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Initial.RefreshScaledStyles();
        }
    }
    public int? Anchor { get; private set; } = 4;
    public SKPoint Pivot { get; private set; }
    public SKRect OriginalFrame => Initial.StartFrame;

    internal FreeTransformSession(TransformEdit initial)
    {
        Initial = initial;
        OriginalWarp = initial.Layers.Count == 1 ? initial.Layers[0].Warp : null;
        SetAnchor(initial, 4);
    }

    public void SetPivot(SKPoint point)
    {
        if (!float.IsFinite(point.X) || !float.IsFinite(point.Y)) return;
        Anchor = null;
        Pivot = point;
    }

    public void SetAnchor(TransformEdit edit, int index)
    {
        if (index is < 0 or > 8) throw new ArgumentOutOfRangeException(nameof(index));
        Anchor = index;
        Pivot = AnchorPosition(edit, index);
    }

    private static SKPoint AnchorPosition(TransformEdit edit, int index)
    {
        var p = edit.Corners();
        var x = index % 3 * .5f;
        var y = index / 3 * .5f;
        static SKPoint Mix(SKPoint a, SKPoint b, float f) => new(a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f);
        return Mix(Mix(p[0], p[1], x), Mix(p[3], p[2], x), y);
    }

    public SKPoint PreviewPivot(TransformEdit edit)
    {
        if (Anchor is { } index) return AnchorPosition(edit, index);
        if (!edit.TryGetChange(out var change)) return Pivot;
        var point = change.MapPoint(Pivot);
        return float.IsFinite(point.X) && float.IsFinite(point.Y) ? point : Pivot;
    }

    internal void Follow(TransformEdit edit)
    {
        Pivot = PreviewPivot(edit);
        if (!edit.HasChanges) return;
        if (!edit.IsMovingAutoLayout) OnlyLayoutMoves = false;
        if (Anchor != 4 && (edit.Frame.Size != edit.StartFrame.Size || edit.Rotation != edit.StartRotation))
            UsedFixedPivot = true;
    }
}

public sealed partial class TransformEdit
{
    private readonly SKPoint[]? startQuad;

    internal TransformEdit NextGesture() => new(session, Layers.ToList(), masks.Select(m => m.Layer).ToList(), maskTarget, previous: this)
        { ShapePreview = ShapePreview };

    private SKPoint[] MapSharedCorners()
    {
        var source = Geometry.RectToQuad(1, 1, FrameCorners(StartFrame, StartRotation));
        if (!source.TryInvert(out var inverse)) return startQuad!;
        var map = inverse.PostConcat(Geometry.RectToQuad(1, 1, FrameCorners(Frame, Rotation)));
        var corners = startQuad!.Select(map.MapPoint).ToArray();
        // Keep the winding used by hit testing and the convexity check after a flip.
        if (Frame.Width < 0) corners = [corners[1], corners[0], corners[3], corners[2]];
        if (Frame.Height < 0) corners = [corners[3], corners[2], corners[1], corners[0]];
        return corners;
    }

    public void RotateBy(double degrees, SKPoint pivot)
    {
        if (!double.IsFinite(degrees)) return;
        var center = new SKPoint(StartFrame.MidX, StartFrame.MidY);
        var next = RotatePoint(center, pivot, degrees);
        var box = StartFrame;
        box.Offset(next - center);
        Set(box, Normalize(StartRotation + degrees % 360));
    }

    // Keep exact quarter turns exact through both frame and child placement.
    private static SKPoint RotatePoint(SKPoint point, SKPoint pivot, double degrees)
    {
        if (point == pivot) return point;
        var vector = point - pivot;
        return (degrees % 360) switch
        {
            0 => point,
            90 or -270 => pivot + new SKPoint(-vector.Y, vector.X),
            -90 or 270 => pivot + new SKPoint(vector.Y, -vector.X),
            180 or -180 => pivot - vector,
            _ => SKMatrix.CreateRotationDegrees((float)(degrees % 360), pivot.X, pivot.Y).MapPoint(point)
        };
    }

    internal void ScaleBy(float sx, float sy, SKPoint pivot)
    {
        var center = new SKPoint(StartFrame.MidX, StartFrame.MidY);
        var rotation = SKMatrix.CreateRotationDegrees((float)StartRotation);
        var offset = SKMatrix.CreateRotationDegrees((float)-StartRotation).MapVector(center - pivot);
        var next = pivot + rotation.MapVector(new SKPoint(offset.X * sx, offset.Y * sy));
        var w = StartFrame.Width * sx;
        var h = StartFrame.Height * sy;
        Set(SKRect.Create(next.X - w / 2, next.Y - h / 2, w, h), StartRotation);
    }

    // Unit coordinates are independent of any replacement live text/shape cache.
    internal bool TryGetChange(out SKMatrix change)
    {
        change = SKMatrix.Identity;
        if (layers.Count == 0 || maskTarget != null || hasFrameOverride) return false;
        var (layer, start) = layers[0];
        if (Same(start.Translated(layer.Transform.X - start.X, layer.Transform.Y - start.Y), layer.Transform))
        {
            change = SKMatrix.CreateTranslation((float)(layer.Transform.X - start.X), (float)(layer.Transform.Y - start.Y));
            return true;
        }
        if (!start.Matrix(1, 1).TryInvert(out var inverse)) return false;
        change = inverse.PostConcat(layer.Transform.Matrix(1, 1));
        return change.TryInvert(out _);
    }

    internal bool ApplyChange(SKMatrix change)
    {
        if (session.Transform != this || maskTarget != null || hasFrameOverride) return false;
        var mapped = new List<(Layer Layer, LayerTransform Next)>();
        foreach (var (layer, start) in layers)
        {
            var m = start.Matrix(1, 1).PostConcat(change);
            var pixels = layer.Pixels!;
            var bounds = layer.HasWarp ? layer.WarpBounds : SKRect.Create(pixels.Width, pixels.Height);
            bounds.Inflate(layer.EffectMargin, layer.EffectMargin);
            if (!Geometry.HasProjectiveCoverage(start.Matrix(pixels.Width, pixels.Height).PostConcat(change), bounds)) return false;
            var next = change == SKMatrix.CreateTranslation(change.TransX, change.TransY)
                ? start.Translated(change.TransX, change.TransY) : LayerTransform.FromMatrix(m, 1, 1);
            if (!double.IsFinite(next.Width + next.Height + next.X + next.Y) || next.Width < .001 || next.Height < .001) return false;
            mapped.Add((layer, next));
        }
        foreach (var (owner, initial) in masks)
        {
            var mask = owner.Mask!;
            if (!Geometry.HasProjectiveCoverage(initial.Matrix(mask.Width, mask.Height).PostConcat(change),
                SKRect.Create(mask.Width, mask.Height))) return false;
        }
        foreach (var (layer, next) in mapped) layer.Transform = next;
        foreach (var (owner, initial) in masks)
            owner.PlaceMask(initial.Matrix(owner.Mask!.Width, owner.Mask.Height).PostConcat(change));
        return true;
    }

    internal void ScaleLiveStyles()
    {
        foreach (var (layer, start) in layers)
        {
            ScaleLiveStyle(layer, start);
        }
    }

    private static void ScaleLiveStyle(Layer layer, LayerTransform start)
    {
        // Bitmap effects already follow their source matrix. Only regenerated
        // caches need their local style lengths adjusted.
        if (layer.Shape == null && layer.Text == null) return;
        var scale = Math.Sqrt(layer.Transform.Width / start.Width * (layer.Transform.Height / start.Height));
        if (!double.IsFinite(scale) || Math.Abs(scale - 1) < 1e-6) return;
        if (layer.Effects is { } effects) layer.Effects = Layer.ScaleWarpEffects(effects, scale).Clamped();
        if (layer.Shape is { } shape)
            layer.Shape = (shape with
            {
                StrokeWidth = shape.StrokeWidth * scale, LineWidth = shape.LineWidth * scale,
                CornerRadius = shape.CornerRadius * scale, Corners = shape.Corners?.Scaled(scale),
                ContourMargin = shape.ContourMargin * scale
            }).Clamped();
    }
}

public sealed partial class EditorSession
{
    public FreeTransformSession? FreeTransform { get; private set; }
    private sealed record TransformRecipe(SKMatrix Change, SKPoint Center, bool ScaleStyles,
        WarpChange? Warp = null, bool FixedPivot = false);
    private sealed record WarpChange(WarpMesh? Before, WarpMesh? After)
    {
        // Apply node offsets in the target's normalized content domain. A change
        // of grid is replayable onto a fresh layer or a matching grid only.
        public bool Compatible(Layer layer) => After == null || layer.Warp == null ||
            (layer.Warp.Columns == After.Columns && layer.Warp.Rows == After.Rows);

        public WarpMesh? Replay(Layer layer)
        {
            if (After == null) return null;
            var target = WarpGridFor(layer, After.Columns, After.Rows);
            var points = target.Points.ToBuilder();
            for (int i = 0; i < points.Count; ++i)
            {
                var u = (double)(i % (After.Columns + 1)) / After.Columns;
                var v = (double)(i / (After.Columns + 1)) / After.Rows;
                var shift = After.Points[i] - (Before?.Evaluate(u, v) ?? After.Domain.At(u, v));
                points[i] += new WarpPoint(shift.X * target.Domain.Width / After.Domain.Width,
                    shift.Y * target.Domain.Height / After.Domain.Height);
            }
            return new(target.Columns, target.Rows, target.Domain, points.ToImmutable());
        }
    }
    private TransformRecipe? lastTransform;

    // Ctrl+J can continue a run of transformed copies. Keep this separate from
    // Transform Again, which always uses the last single edit. Revision changes
    // invalidate the run on undo, redo or any unrelated document change.
    private sealed record CopySequence(int Revision, HashSet<Guid> Ids, TransformRecipe? Step);
    private CopySequence? copySequence;
    private CopySequence? CurrentCopies => copySequence is { } run && run.Revision == Revision &&
        run.Ids.SetEquals(document.SelectedLayerIds) ? run : null;

    private void RememberCopies(TransformRecipe? step) =>
        copySequence = new(Revision, document.SelectedLayerIds.ToHashSet(), step);

    private static TransformRecipe CombineSteps(TransformRecipe? previous, TransformRecipe next)
    {
        if (previous == null) return next;
        return new(previous.Change.PostConcat(next.Change), previous.Center,
            previous.ScaleStyles || next.ScaleStyles, FixedPivot: previous.FixedPivot || next.FixedPivot);
    }
    public bool CanRepeatTransform => lastTransform != null && !IsInteracting && !IsEditingMask && !IsEditingChannel
        && (lastTransform.Warp is { } warp ? CanWarp && warp.Compatible(ActiveLayer!) : TransformTargets().Count > 0);

    public bool BeginFreeTransform()
    {
        if (FreeTransform != null) return true;
        if (IsEditingChannel || IsEditingMask || IsInTransaction || TransformTargets().Count == 0) return false;
        if (BeginTransform() is not { } edit) return false;
        FreeTransform = new(edit);
        return true;
    }

    public void EndTransformGesture()
    {
        if (FreeTransform is not { } free || Transform is not { } edit || WarpEdit != null) return;
        edit.ReleaseMoveBackdrop();
        free.Follow(edit);
        Transform = edit.NextGesture();
        InvalidateAll();
    }

    public void SetTransformSize(double widthPercent, double heightPercent)
    {
        if (FreeTransform is not { } free || Transform is not { } edit || WarpEdit != null) return;
        if (!(widthPercent is > 0 and <= 100000 && heightPercent is > 0 and <= 100000)) return;
        var sx = (float)(free.OriginalFrame.Width * widthPercent / 100 / edit.StartFrame.Width);
        var sy = (float)(free.OriginalFrame.Height * heightPercent / 100 / edit.StartFrame.Height);
        if (!float.IsFinite(sx + sy) || sx * edit.StartFrame.Width < 1 || sy * edit.StartFrame.Height < 1) return;
        edit.ScaleBy(sx, sy, free.Pivot);
        EndTransformGesture();
    }

    public void RotateFreeTransform(double delta)
    {
        if (FreeTransform is not { } free || Transform is not { } edit || WarpEdit != null) return;
        edit.RotateBy(delta, free.Pivot);
        EndTransformGesture();
    }

    public void FlipFreeTransform(bool horizontal)
    {
        if (FreeTransform is not { } free || Transform is not { } edit || WarpEdit != null) return;
        edit.ScaleBy(horizontal ? -1 : 1, horizontal ? 1 : -1, free.Pivot);
        EndTransformGesture();
    }

    public void ResetFreeTransform()
    {
        if (FreeTransform == null) return;
        CancelTransform();
        BeginFreeTransform();
    }

    public bool CanResetLayerTransform => !IsInteracting && !IsEditingMask && !IsEditingChannel &&
        document.SelectedLayerIds.Count == 1 && ActiveLayer is { Pixels: not null, PlacedGradient: null } layer &&
        !PositionLocked(layer) && !TransformEdit.Same(layer.Transform, NaturalPlacement(layer));

    // Live objects retain their current editable source, including any text reflow.
    private static LayerTransform NaturalPlacement(Layer layer)
    {
        var pixels = layer.Pixels!;
        var source = layer.ControlSourceBounds;
        var placement = layer.ControlTransform;
        var original = LayerTransform.Identity(pixels.Width, pixels.Height);
        if (layer.Transform == original.Translated(layer.Transform.X, layer.Transform.Y)) return layer.Transform;
        return original.Translated(placement.X + (placement.Width - source.Width) / 2 - source.Left,
            placement.Y + (placement.Height - source.Height) / 2 - source.Top);
    }

    public void ResetLayerTransform()
    {
        if (!CanResetLayerTransform || ActiveLayer is not { } layer) return;
        Apply("Reset Layer Transform", () =>
        {
            layer.Transform = NaturalPlacement(layer);
            ReflowLayoutAncestors(layer);
        });
        InvalidateAll();
        LayersChanged?.Invoke();
    }

    public bool RepeatTransform(bool duplicate = false)
    {
        if (!CanRepeatTransform || lastTransform is not { } recipe) return false;
        return ReplayTransform(recipe, duplicate);
    }

    private bool ReplayTransform(TransformRecipe recipe, bool duplicate)
    {
        if (BeginTransform("Transform", duplicate) is not { } edit) return false;
        pendingName = duplicate ? "Transform Again with Copy" : "Transform Again";
        try
        {
            var offset = new SKPoint(edit.StartFrame.MidX, edit.StartFrame.MidY) - recipe.Center;
            // A user-positioned pivot stays in document space for radial copies.
            // The default center follows the next selection instead.
            var map = recipe.FixedPivot ? recipe.Change : SKMatrix.CreateTranslation(-offset.X, -offset.Y).PostConcat(recipe.Change)
                .PostConcat(SKMatrix.CreateTranslation(offset.X, offset.Y));
            if (!edit.ApplyChange(map)) { CancelTransform(); return false; }
            bool meshChanged = false;
            if (recipe.Warp is { } warp)
            {
                var target = edit.Layers.Single();
                var mesh = warp.Replay(target);
                if (mesh?.IsIdentity == true) mesh = null;
                if (!Equals(mesh, target.Warp))
                {
                    meshChanged = true;
                    ValidateWarp(target, mesh, currentGrid: target.Warp == null);
                    if (mesh != null && target.Warp == null) EmbedWarpCoverage(target);
                    target.Warp = mesh;
                    ValidateWarp(target, mesh);
                }
            }
            if (!meshChanged && !edit.HasChanges) { CancelTransform(); return false; }
            var previous = History.CurrentId;
            CompleteTransform(recipe, meshChanged);
            return History.CurrentId != previous;
        }
        catch { CancelTransform(); throw; }
    }
}
