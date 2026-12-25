using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Editing;

public enum TransformHandle { None, Move, TopLeft, Top, TopRight, Right, BottomRight, Bottom, BottomLeft, Left, Rotate }

/// <summary>
/// An interactive move/scale/rotate of the selected layers. Every change is computed from the transforms captured
/// when the drag started, so rounding never accumulates.
/// </summary>
public sealed partial class TransformEdit
{
    private readonly EditorSession session;
    private readonly List<(Layer Layer, LayerTransform Start)> layers;
    // Folder and adjustment masks live in document space; they follow a move so they stay over their content.
    private readonly List<(Layer Layer, LayerTransform Start)> masks;
    private readonly Layer? maskTarget;
    private readonly bool hasFrameOverride;
    private SKPoint[]? overrideCorners;
    private SKPoint[]? distortedResizeCorners;
    private sealed record LayoutPlacement(Layer Layer, AutoLayout? Layout, LayoutImageFrame? ImageFrame,
        LayerTransform? MaskTransform, SKMatrix? IndependentMask);
    private LayoutPlacement[]? layoutPlacements;
    private (Layer[] Below, Layer[] Above)? moveLayers;
    private bool checkedMoveLayers;
    private (SKBitmap Pixels, SKRectI Viewport, RenderView View)? moveBackdrop;
    public bool IsMovingAutoLayout { get; private set; }

    /// <summary>The frame being manipulated: an unrotated rectangle plus a rotation about its center.</summary>
    public SKRect StartFrame { get; }
    internal bool CreatedCopies { get; init; }
    public double StartRotation { get; }
    public SKRect Frame { get; private set; }
    public double Rotation { get; private set; }
    public IReadOnlyList<Layer> Layers { get; }
    public IReadOnlySet<Guid> MovingLayerIds { get; }

    internal TransformEdit(EditorSession session, List<Layer> targets, List<Layer> maskOwners, Layer? maskTarget = null, LayerTransform? frameOverride = null,
        TransformEdit? previous = null)
    {
        this.session = session;
        this.maskTarget = maskTarget;
        hasFrameOverride = frameOverride != null;
        Layers = maskTarget != null ? [] : targets.AsReadOnly();
        MovingLayerIds = Layers.Select(layer => layer.Id).ToHashSet();
        if (maskTarget != null)
            targets = [new Layer { Pixels = maskTarget.Mask, Transform = maskTarget.MaskTransform ?? LayerTransform.FromMatrix(maskTarget.MaskMatrix, maskTarget.Mask!.Width, maskTarget.Mask.Height) }];
        layers = targets.Select(l => (l, l.Transform)).ToList();
        masks = maskOwners.Select(l => (l, LayerTransform.FromMatrix(l.MaskMatrix, l.Mask!.Width, l.Mask.Height))).ToList();
        if (frameOverride is { } frame)
        {
            StartFrame = SKRect.Create((float)frame.X, (float)frame.Y, (float)frame.Width, (float)frame.Height); StartRotation = frame.Rotation;
        }
        else if (previous != null && layers.Count > 1)
        {
            StartFrame = previous.Frame.Standardized;
            StartRotation = previous.Rotation;
            startQuad = overrideCorners = previous.overrideCorners;
        }
        else if (layers.Count == 0) StartFrame = new SKRect(0, 0, session.Document.Width, session.Document.Height);
        else if (layers.Count == 1)
        {
            var t = maskTarget != null ? layers[0].Start : layers[0].Layer.ControlTransform;
            StartFrame = SKRect.Create((float)t.X, (float)t.Y, (float)t.Width, (float)t.Height);
            StartRotation = t.Rotation;
        }
        else
        {
            var bounds = SKRect.Empty;
            foreach (var (layer, _) in layers) bounds = bounds.IsEmpty ? layer.ControlBounds : SKRect.Union(bounds, layer.ControlBounds);
            StartFrame = bounds;
        }
        Frame = StartFrame;
        Rotation = StartRotation;
    }

    /// <summary>
    /// The frame's document-space corners, top-left first. A distorted layer's frame is the distorted shape itself, so
    /// the handles sit where the corners were dragged to rather than on the rectangle they started from.
    /// </summary>
    public SKPoint[] Corners() => DistortedCorners() ?? FrameCorners(Frame, Rotation);

    /// <summary>Rotation preserves the local size. Distortion changes the visible
    /// extents without necessarily changing the underlying scale rectangle.</summary>
    public SKSize DisplaySize
    {
        get
        {
            if (DistortedCorners() is not { } points) return Frame.Standardized.Size;
            return new(points.Max(p => p.X) - points.Min(p => p.X), points.Max(p => p.Y) - points.Min(p => p.Y));
        }
    }

    private SKPoint[]? DistortedCorners()
    {
        if (overrideCorners != null) return overrideCorners;
        if (!hasFrameOverride && layers.Count == 1 && layers[0].Layer is { Transform.Distort: not null } distorted)
            return (maskTarget != null ? distorted.Transform : distorted.ControlTransform).FrameCorners();
        return null;
    }

    private static SKPoint[] FrameCorners(SKRect frame, double rotation) =>
        new LayerTransform { X = frame.Left, Y = frame.Top, Width = frame.Width, Height = frame.Height, Rotation = rotation }.FrameCorners();

    public void Set(SKRect frame, double rotation) => Set(frame, rotation, null);

    private void Set(SKRect frame, double rotation, SKPoint? layoutDelta)
    {
        if (session.Transform != this) return; // Already committed or cancelled.
        var before = Area();
        Frame = frame;
        Rotation = rotation;
        overrideCorners = startQuad == null ? null : MapSharedCorners();
        if (layoutDelta is { } delta)
        {
            MoveMasks();
            foreach (var (layer, start) in layers) layer.Transform = start.Translated(delta.X, delta.Y);
            SetLayoutPlacement(delta);
        }
        else
        {
            if (IsMovingAutoLayout) SetLayoutPlacement(null);
            Update();
        }
        SyncMask();
        session.Invalidate(Geometry.Union(before, Area()));
    }

    public void MoveBy(float dx, float dy) => MoveBy(dx, dy, null);

    internal void MoveBy(float dx, float dy, Layer? individualRoot)
    {
        layoutPlacements ??= maskTarget != null || hasFrameOverride || session.IsEditingMask || session.IsEditingChannel
            ? []
            : session.LayoutMovePlacementTargets(individualRoot).Select(layer => new LayoutPlacement(layer, layer.AutoLayout, layer.LayoutFrame,
                layer.MaskTransform, layer.Mask != null && !layer.MaskLinked ? layer.MaskMatrix : null)).ToArray();
        var frame = SKRect.Create(StartFrame.Left + dx, StartFrame.Top + dy, StartFrame.Width, StartFrame.Height);
        if (frame == Frame && overrideCorners == null && (IsMovingAutoLayout || layoutPlacements.Length == 0)) return;
        Set(frame,
            layoutPlacements.Length > 0 ? StartRotation : Rotation, layoutPlacements.Length > 0 ? new SKPoint(dx, dy) : null);
    }

    internal bool TryRenderMoveView(SKBitmap target, SKRectI viewport, SKRectI dirty, RenderView view)
    {
        var document = session.Document;
        if (document.WorkingDepth != ColorDepth.Eight
            || (long)viewport.Width * viewport.Height * 4 > 16 * 1024 * 1024
            || maskTarget != null || masks.Count > 0 || IsMovingAutoLayout) return false;
        if (!checkedMoveLayers)
        {
            checkedMoveLayers = true;
            var roots = document.Layers;
            var first = roots.FindIndex(layer => MovingLayerIds.Contains(layer.Id));
            // Keep clipping chains together. Adjustments with a sampling halo also need the layers below each band.
            if (first >= 3 && !roots[first].Clipped && Layers.All(roots.Contains)
                && DocumentRenderer.SamplingMargin(document) == 0 && !DocumentRenderer.HasMultipleSceneLightLayers(roots))
                moveLayers = (roots.Take(first).ToArray(), roots.Skip(first).ToArray());
        }
        if (moveLayers is not { } split) return false;
        // Reuse a warm exact GPU viewport when possible. A cold or unsupported
        // frame can still take the cached CPU backdrop path.
        if (DocumentRenderer.TryRenderGpu(document, target, dirty, view, options: null))
        {
            Pixels.Invalidate(target);
            return true;
        }
        if (moveBackdrop is not { } cached || cached.View != view || cached.Viewport != viewport)
        {
            ReleaseMoveBackdrop();
            var pixels = Pixels.NewWorkingColor(viewport.Width, viewport.Height, document.WorkingDepth, document.Profile);
            try
            {
                DocumentRenderer.RenderMoveBands(document, pixels, viewport, viewport, view, split.Below);
                moveBackdrop = (pixels, viewport, view);
            }
            catch { pixels.Dispose(); throw; }
            cached = moveBackdrop.Value;
        }
        // Start from the already blended lower layers in the working color space, then apply the same remaining layers.
        DocumentRenderer.RenderMoveBands(document, target, viewport, dirty, view, split.Above, cached.Pixels);
        return true;
    }

    internal void ReleaseMoveBackdrop()
    {
        moveBackdrop?.Pixels.Dispose();
        moveBackdrop = null;
    }

    private void SetLayoutPlacement(SKPoint? delta)
    {
        IsMovingAutoLayout = delta != null;
        foreach (var (layer, layout, frame, mask, placement) in layoutPlacements!)
        {
            layer.AutoLayout = layout;
            layer.LayoutFrame = frame;
            if (delta is { } offset) layer.TranslateLayout(offset.X, offset.Y);
            if (placement is not { } matrix) continue;
            if (delta is { } shift && shift != SKPoint.Empty) layer.PlaceMask(matrix.PostConcat(SKMatrix.CreateTranslation(shift.X, shift.Y)));
            else layer.MaskTransform = mask;
        }
    }

    /// <summary>Drags a resize handle, optionally snapping to the canvas edges and layout guides.</summary>
    public (float? SnapX, float? SnapY) Resize(TransformHandle handle, SKPoint point, bool free, bool fromCenter, float snapTolerance = 0,
        SKPoint? pointerStart = null, SKPoint? pivot = null)
    {
        // Work in the frame's own unrotated space.
        var unrotate = SKMatrix.CreateRotationDegrees((float)-StartRotation, StartFrame.MidX, StartFrame.MidY);
        if (pointerStart is { } start && (fromCenter && pivot != null || startQuad != null ||
            !hasFrameOverride && layers.Count == 1 && layers[0].Start.Distort is { Length: 8 }))
            return ResizeDistorted(handle, unrotate.MapVector(point - start), unrotate, free, fromCenter, snapTolerance, pivot);
        var p = unrotate.MapPoint(point);
        float left = StartFrame.Left, top = StartFrame.Top, right = StartFrame.Right, bottom = StartFrame.Bottom;
        var movesLeft = handle is TransformHandle.TopLeft or TransformHandle.Left or TransformHandle.BottomLeft;
        var movesRight = handle is TransformHandle.TopRight or TransformHandle.Right or TransformHandle.BottomRight;
        var movesTop = handle is TransformHandle.TopLeft or TransformHandle.Top or TransformHandle.TopRight;
        var movesBottom = handle is TransformHandle.BottomLeft or TransformHandle.Bottom or TransformHandle.BottomRight;
        if (pointerStart is { } press)
        {
            // A handle has a hit area. Preserve where inside it the press landed.
            var delta = unrotate.MapVector(point - press);
            p = new((movesLeft ? left : right) + delta.X, (movesTop ? top : bottom) + delta.Y);
        }
        if (movesLeft) left = p.X;
        if (movesRight) right = p.X;
        if (movesTop) top = p.Y;
        if (movesBottom) bottom = p.Y;

        if (fromCenter)
        {
            // Reflect the dragged sides before applying the aspect ratio to the new dimensions.
            if (movesLeft) right = 2 * StartFrame.MidX - left;
            if (movesRight) left = 2 * StartFrame.MidX - right;
            if (movesTop) bottom = 2 * StartFrame.MidY - top;
            if (movesBottom) top = 2 * StartFrame.MidY - bottom;
        }
        if (!free && StartFrame.Width > 0 && StartFrame.Height > 0)
        {
            var aspect = StartFrame.Width / StartFrame.Height;
            float w = right - left, h = bottom - top;
            if ((movesLeft || movesRight) && (movesTop || movesBottom))
            {
                if (Math.Abs(w) / aspect > Math.Abs(h)) h = Math.Abs(w) / aspect * Math.Sign(h == 0 ? 1 : h);
                else w = Math.Abs(h) * aspect * Math.Sign(w == 0 ? 1 : w);
            }
            else if (movesLeft || movesRight) h = Math.Abs(w) / aspect;
            else w = Math.Abs(h) * aspect;

            if (fromCenter)
            {
                // Keep both dimensions large enough to transform, even as the handle crosses the center.
                var centeredWidth = MathF.Max(MathF.Abs(w), MathF.Max(1, aspect));
                w = MathF.CopySign(centeredWidth, w);
                h = MathF.CopySign(centeredWidth / aspect, h);
            }
            if (!fromCenter && movesLeft) left = right - w;
            else if (!fromCenter && movesRight) right = left + w;
            else { left = StartFrame.MidX - w / 2; right = StartFrame.MidX + w / 2; }
            if (!fromCenter && movesTop) top = bottom - h;
            else if (!fromCenter && movesBottom) bottom = top + h;
            else { top = StartFrame.MidY - h / 2; bottom = StartFrame.MidY + h / 2; }
        }
        if (Math.Abs(right - left) < 1)
        {
            if (fromCenter) left = StartFrame.MidX - .5f;
            right = left + 1;
        }
        if (Math.Abs(bottom - top) < 1)
        {
            if (fromCenter) top = StartFrame.MidY - .5f;
            bottom = top + 1;
        }

        // Resizing moves the center; keep the opposite edge fixed on screen by rotating the new center back.
        var rotate = SKMatrix.CreateRotationDegrees((float)StartRotation, StartFrame.MidX, StartFrame.MidY);
        (float? SnapX, float? SnapY) guides = default;
        var horizontal = movesLeft || movesRight;
        var vertical = movesTop || movesBottom;
        if (snapTolerance > 0 && (horizontal || vertical) && session.View.Snap)
        {
            var midX = (left + right) / 2;
            var midY = (top + bottom) / 2;
            var grab = new SKPoint(movesLeft ? left : movesRight ? right : midX, movesTop ? top : movesBottom ? bottom : midY);
            var anchor = fromCenter ? new SKPoint(midX, midY)
                : new SKPoint(movesLeft ? right : movesRight ? left : midX, movesTop ? bottom : movesBottom ? top : midY);
            var freeCorner = free && horizontal && vertical;
            var frame = new SKRect(left, top, right, bottom);
            var grip = rotate.MapPoint(grab);
            var ray = rotate.MapVector(grab - anchor);
            ReadOnlySpan<SKPoint> corners = [new(left, top), new(right, top), new(right, bottom), new(left, bottom)];
            var (snapped, x, y) = SnapResizeGrip(corners, anchor, grip, ray, rotate, snapTolerance, free, horizontal, vertical);
            if (x.HasValue || y.HasValue)
            {
                var target = unrotate.MapPoint(snapped);
                var next = frame;
                if (freeCorner)
                {
                    var delta = target - grab;
                    if (movesLeft) { next.Left += delta.X; if (fromCenter) next.Right -= delta.X; }
                    else { next.Right += delta.X; if (fromCenter) next.Left -= delta.X; }
                    if (movesTop) { next.Top += delta.Y; if (fromCenter) next.Bottom -= delta.Y; }
                    else { next.Bottom += delta.Y; if (fromCenter) next.Top -= delta.Y; }
                }
                else
                {
                    var factor = horizontal ? (target.X - anchor.X) / (grab.X - anchor.X) : (target.Y - anchor.Y) / (grab.Y - anchor.Y);
                    if (!free || horizontal) { next.Left = anchor.X + (left - anchor.X) * factor; next.Right = anchor.X + (right - anchor.X) * factor; }
                    if (!free || vertical) { next.Top = anchor.Y + (top - anchor.Y) * factor; next.Bottom = anchor.Y + (bottom - anchor.Y) * factor; }
                }
                if (Math.Abs(next.Width) >= 1 && Math.Abs(next.Height) >= 1 && next.Width * (right - left) > 0 && next.Height * (bottom - top) > 0)
                {
                    (left, top, right, bottom) = (next.Left, next.Top, next.Right, next.Bottom);
                    guides = (x, y);
                }
            }
        }
        var center = rotate.MapPoint((left + right) / 2, (top + bottom) / 2);
        float width = right - left, height = bottom - top;
        Set(new SKRect(center.X - width / 2, center.Y - height / 2, center.X + width / 2, center.Y + height / 2), StartRotation);
        return guides;
    }

    private (float? SnapX, float? SnapY) ResizeDistorted(TransformHandle handle, SKPoint delta, SKMatrix unrotate,
        bool free, bool fromCenter, float snapTolerance, SKPoint? pivot)
    {
        if (distortedResizeCorners == null)
        {
            distortedResizeCorners = DistortionStartCorners();
            for (int i = 0; i < distortedResizeCorners.Length; i++)
                distortedResizeCorners[i] = unrotate.MapPoint(distortedResizeCorners[i]);
        }
        var (index, edge, horizontal, vertical) = handle switch
        {
            TransformHandle.TopLeft => (0, false, true, true), TransformHandle.TopRight => (1, false, true, true),
            TransformHandle.BottomRight => (2, false, true, true), TransformHandle.BottomLeft => (3, false, true, true),
            TransformHandle.Top => (0, true, false, true), TransformHandle.Right => (1, true, true, false),
            TransformHandle.Bottom => (2, true, false, true), TransformHandle.Left => (3, true, true, false),
            _ => throw new ArgumentOutOfRangeException(nameof(handle))
        };
        var grab = Grip(index);
        var opposite = Grip((index + 2) % 4);
        var anchor = fromCenter ? Midpoint(Midpoint(distortedResizeCorners[0], distortedResizeCorners[2]),
            Midpoint(distortedResizeCorners[1], distortedResizeCorners[3])) : opposite;
        if (fromCenter && pivot is { } origin) anchor = unrotate.MapPoint(origin);
        var span = grab - anchor;
        // Near-aligned grips still need a stable scale along each axis.
        var spanX = MathF.Abs(span.X) >= 1 ? span.X : (index is 0 or 3 ? -1 : 1) * StartFrame.Width / (fromCenter ? 2 : 1);
        var spanY = MathF.Abs(span.Y) >= 1 ? span.Y : (index < 2 ? -1 : 1) * StartFrame.Height / (fromCenter ? 2 : 1);
        float sx = horizontal ? 1 + delta.X / spanX : 1;
        float sy = vertical ? 1 + delta.Y / spanY : 1;
        var minX = 1 / MathF.Max(1, StartFrame.Width);
        var minY = 1 / MathF.Max(1, StartFrame.Height);
        if (!free)
        {
            var magnitude = horizontal && vertical ? MathF.Max(MathF.Abs(sx), MathF.Abs(sy)) : MathF.Abs(horizontal ? sx : sy);
            sx = MathF.CopySign(magnitude, sx);
            sy = MathF.CopySign(magnitude, sy);
            minX = minY = MathF.Max(minX, minY);
        }
        sx = MathF.CopySign(MathF.Max(MathF.Abs(sx), minX), sx);
        sy = MathF.CopySign(MathF.Max(MathF.Abs(sy), minY), sy);
        var rotate = SKMatrix.CreateRotationDegrees((float)StartRotation, StartFrame.MidX, StartFrame.MidY);
        (float? SnapX, float? SnapY) guides = default;
        if (snapTolerance > 0 && session.View.Snap)
        {
            Span<SKPoint> corners = stackalloc SKPoint[4];
            for (int i = 0; i < corners.Length; i++) corners[i] = Scale(distortedResizeCorners[i]);
            var grip = rotate.MapPoint(Scale(grab));
            var along = new SKPoint(free && !horizontal ? 0 : span.X * sx, free && !vertical ? 0 : span.Y * sy);
            var ray = rotate.MapVector(along);
            var (snapped, x, y) = SnapResizeGrip(corners, anchor, grip, ray, rotate, snapTolerance, free, horizontal, vertical);
            if (x.HasValue || y.HasValue)
            {
                var adjustment = unrotate.MapVector(snapped - grip);
                float nextX = sx, nextY = sy;
                if (free && horizontal && vertical)
                {
                    nextX += adjustment.X / spanX;
                    nextY += adjustment.Y / spanY;
                }
                else
                {
                    var factor = 1 + (adjustment.X * along.X + adjustment.Y * along.Y) / along.LengthSquared;
                    if (!free || horizontal) nextX *= factor;
                    if (!free || vertical) nextY *= factor;
                }
                if (MathF.Abs(nextX) >= minX && MathF.Abs(nextY) >= minY && nextX * sx > 0 && nextY * sy > 0)
                    (sx, sy, guides) = (nextX, nextY, (x, y));
            }
        }
        if (sx == 1 && sy == 1) Set(StartFrame, StartRotation);
        else
        {
            var center = rotate.MapPoint(Scale(new SKPoint(StartFrame.MidX, StartFrame.MidY)));
            var halfWidth = StartFrame.Width * sx / 2;
            var halfHeight = StartFrame.Height * sy / 2;
            Set(new SKRect(center.X - halfWidth, center.Y - halfHeight, center.X + halfWidth, center.Y + halfHeight), StartRotation);
        }
        return guides;

        SKPoint Grip(int i) => edge ? Midpoint(distortedResizeCorners[i], distortedResizeCorners[(i + 1) % 4]) : distortedResizeCorners[i];
        SKPoint Scale(SKPoint p) => new(anchor.X + (p.X - anchor.X) * sx, anchor.Y + (p.Y - anchor.Y) * sy);
        static SKPoint Midpoint(SKPoint a, SKPoint b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
    }

    private (SKPoint Point, float? X, float? Y) SnapResizeGrip(ReadOnlySpan<SKPoint> corners, SKPoint anchor, SKPoint grip,
        SKPoint ray, SKMatrix rotation, float tolerance, bool free, bool horizontal, bool vertical)
    {
        var freeCorner = free && horizontal && vertical;
        var (snapped, x, y) = SnapHandle(grip, tolerance, freeCorner ? null : ray);
        if (!session.View.SnapToDocumentBounds || maskTarget != null || hasFrameOverride) return (snapped, x, y);
        var (canvasPoint, canvasX, canvasY) = SnapResizeToCanvas(corners, anchor, grip, ray, rotation, tolerance, free, horizontal, vertical);
        if (freeCorner)
        {
            if (canvasX.HasValue && (!x.HasValue || MathF.Abs(canvasPoint.X - grip.X) <= MathF.Abs(snapped.X - grip.X)))
                (snapped.X, x) = (canvasPoint.X, canvasX);
            if (canvasY.HasValue && (!y.HasValue || MathF.Abs(canvasPoint.Y - grip.Y) <= MathF.Abs(snapped.Y - grip.Y)))
                (snapped.Y, y) = (canvasPoint.Y, canvasY);
        }
        else if ((canvasX.HasValue || canvasY.HasValue) &&
            ((!x.HasValue && !y.HasValue) || SKPoint.Distance(canvasPoint, grip) <= SKPoint.Distance(snapped, grip)))
            return (canvasPoint, canvasX, canvasY);
        return (snapped, x, y);
    }

    private (SKPoint Point, float? X, float? Y) SnapResizeToCanvas(ReadOnlySpan<SKPoint> corners, SKPoint anchor, SKPoint grip,
        SKPoint ray, SKMatrix rotation, float tolerance, bool free, bool horizontal, bool vertical)
    {
        var width = session.Document.Width;
        var height = session.Document.Height;
        if (free && horizontal && vertical)
        {
            var x = BoundaryNear(grip.X, width, tolerance);
            var y = BoundaryNear(grip.Y, height, tolerance);
            return (new SKPoint(x ?? grip.X, y ?? grip.Y), x, y);
        }

        // Along a one-dimensional resize, each corner travels in proportion to the handle's movement.
        // Consider the frame's actual outer edges, including the perpendicular edges of a proportional side drag.
        var length = SKPoint.Distance(ray, SKPoint.Empty);
        if (length < 1e-6f) return (grip, null, null);
        Span<SKPoint> points = stackalloc SKPoint[4];
        var first = points[0] = rotation.MapPoint(corners[0]);
        var bounds = new SKRect(first.X, first.Y, first.X, first.Y);
        for (int i = 1; i < corners.Length; i++)
        {
            var p = points[i] = rotation.MapPoint(corners[i]);
            bounds.Left = MathF.Min(bounds.Left, p.X);
            bounds.Right = MathF.Max(bounds.Right, p.X);
            bounds.Top = MathF.Min(bounds.Top, p.Y);
            bounds.Bottom = MathF.Max(bounds.Bottom, p.Y);
        }
        var maxChange = tolerance / length;
        var change = 0f;
        float? snapX = null, snapY = null;
        for (int i = 0; i < corners.Length; i++)
        {
            var point = points[i];
            var offset = corners[i] - anchor;
            if (free && !horizontal) offset.X = 0;
            if (free && !vertical) offset.Y = 0;
            var velocity = rotation.MapVector(offset);
            if (MathF.Abs(point.X - bounds.Left) < .001f || MathF.Abs(point.X - bounds.Right) < .001f)
                Consider(point.X, velocity.X, width, ref snapX, ref snapY);
            if (MathF.Abs(point.Y - bounds.Top) < .001f || MathF.Abs(point.Y - bounds.Bottom) < .001f)
                Consider(point.Y, velocity.Y, height, ref snapY, ref snapX);
        }
        return (new SKPoint(grip.X + change * ray.X, grip.Y + change * ray.Y), snapX, snapY);

        void Consider(float position, float velocity, float extent, ref float? line, ref float? other)
        {
            if (MathF.Abs(velocity) < 1e-6f ||
                BoundaryNear(position, extent, maxChange * MathF.Abs(velocity)) is not { } boundary) return;
            var candidate = (boundary - position) / velocity;
            if (1 + candidate <= 0 || MathF.Abs(candidate) > maxChange) return;
            if ((snapX.HasValue || snapY.HasValue) && MathF.Abs(candidate - change) * length < .001f)
            {
                line ??= boundary;
                return;
            }
            change = candidate;
            maxChange = MathF.Abs(candidate);
            line = boundary;
            other = null;
        }
    }

    private static float? BoundaryNear(float position, float extent, float tolerance)
    {
        var boundary = position < extent / 2 ? 0 : extent;
        return MathF.Abs(position - boundary) <= tolerance ? boundary : null;
    }

    public void RotateTo(SKPoint start, SKPoint point, bool snap, SKPoint? pivot = null)
    {
        var center = pivot ?? new SKPoint(StartFrame.MidX, StartFrame.MidY);
        var a0 = Math.Atan2(start.Y - center.Y, start.X - center.X);
        var a1 = Math.Atan2(point.Y - center.Y, point.X - center.X);
        var rotation = StartRotation + (a1 - a0) * 180 / Math.PI;
        if (snap) rotation = Math.Round(rotation / 15) * 15;
        RotateBy(rotation - StartRotation, center);
    }

    private static double Normalize(double degrees)
    {
        degrees %= 360;
        if (degrees > 180) degrees -= 360;
        if (degrees <= -180) degrees += 360;
        return Math.Round(degrees, 2);
    }

    private void MoveMasks()
    {
        foreach (var (layer, start) in masks)
        {
            var transform = MapControlFrame(start, StartFrame, StartRotation, Frame.Standardized, Rotation, Frame.Width < 0, Frame.Height < 0);
            layer.PlaceMask(transform.Matrix(layer.Mask!.Width, layer.Mask.Height));
        }
    }

    private void SyncMask()
    {
        if (maskTarget != null) maskTarget.MaskTransform = layers[0].Layer.Transform;
        session.UpdateChannelTransformPreview(this);
        RefreshShapePreview();
    }

    private SKRectI Area()
    {
        if (masks.Count > 0) return session.Document.Bounds;
        if (maskTarget != null) return session.AffectedArea(maskTarget);
        if (Layers.Count == 1) return session.AffectedArea(Layers[0]);
        return session.AffectedArea(Layers, MovingLayerIds);
    }

    private void Update()
    {
        MoveMasks();
        if (layers.Count == 0) return;
        // A negative width or height means the frame was dragged through itself: a flip.
        bool flipX = Frame.Width < 0, flipY = Frame.Height < 0;
        var frame = Frame.Standardized;
        if (hasFrameOverride && layers.Count == 1)
        {
            var (layer, start) = layers[0];
            var original = new LayerTransform { X = StartFrame.Left, Y = StartFrame.Top, Width = StartFrame.Width, Height = StartFrame.Height, Rotation = StartRotation }.Matrix(1, 1);
            var next = new LayerTransform { X = frame.Left, Y = frame.Top, Width = frame.Width, Height = frame.Height, Rotation = Rotation, FlipHorizontal = flipX, FlipVertical = flipY }.Matrix(1, 1);
            if (Frame == StartFrame && Rotation == StartRotation) layer.Transform = start;
            else if (original.TryInvert(out var inverse))
                layer.Transform = LayerTransform.FromMatrix(start.Matrix(layer.SourceSize.Width, layer.SourceSize.Height).PostConcat(inverse.PostConcat(next)), layer.SourceSize.Width, layer.SourceSize.Height);
            return;
        }
        foreach (var (layer, start) in layers)
            layer.Transform = MapControlFrame(start, StartFrame, StartRotation, frame, Rotation, flipX, flipY);
    }

    /// <summary>Maps a content frame without changing, cropping or resampling its padded source bitmap or mask.</summary>
    internal static LayerTransform MapControlFrame(LayerTransform start, SKRect original, double originalRotation, SKRect frame, double rotation, bool flipX = false, bool flipY = false)
    {
        if (frame == original && rotation == originalRotation && !flipX && !flipY) return start;
        if (rotation == originalRotation && !flipX && !flipY && frame.Size == original.Size)
            return start.Translated(frame.Left - original.Left, frame.Top - original.Top);
        double sx = frame.Width / Math.Max(1e-6, original.Width), sy = frame.Height / Math.Max(1e-6, original.Height);
        var relative = start.Rotation - originalRotation;
        if (relative != 0 && Math.Abs(sx - sy) > 1e-6)
        {
            // An anisotropic scale in the selection's axes shears rotated children.
            // Compose in document space, including any pre-existing perspective.
            var change = SKMatrix.CreateRotationDegrees((float)-originalRotation, original.MidX, original.MidY)
                .PostConcat(SKMatrix.CreateTranslation(-original.MidX, -original.MidY))
                .PostConcat(SKMatrix.CreateScale((float)(flipX ? -sx : sx), (float)(flipY ? -sy : sy)))
                .PostConcat(SKMatrix.CreateTranslation(frame.MidX, frame.MidY))
                .PostConcat(SKMatrix.CreateRotationDegrees((float)rotation, frame.MidX, frame.MidY));
            return LayerTransform.FromMatrix(start.Matrix(1, 1).PostConcat(change), 1, 1);
        }
        var local = RotatePoint(start.Center, new(original.MidX, original.MidY), -originalRotation);
        var x = (flipX ? original.Right - local.X : local.X - original.Left) * sx + frame.Left;
        var y = (flipY ? original.Bottom - local.Y : local.Y - original.Top) * sy + frame.Top;
        var center = RotatePoint(new((float)x, (float)y), new(frame.MidX, frame.MidY), rotation);
        return start with
        {
            X = center.X - start.Width * sx / 2, Y = center.Y - start.Height * sy / 2,
            Width = start.Width * sx, Height = start.Height * sy,
            Rotation = relative == 0 ? rotation : Normalize(rotation + (flipX ^ flipY ? -relative : relative)),
            FlipHorizontal = start.FlipHorizontal ^ flipX, FlipVertical = start.FlipVertical ^ flipY,
            Distort = start.Distort == null ? null : ScaleDistort(start.Distort, sx, sy, flipX, flipY)
        };
    }

    /// <summary>True when any layer ended up somewhere other than where it started.</summary>
    public bool HasChanges => layers.Any(l => !Same(l.Layer.Transform, l.Start))
        || masks.Any(m => !Same(LayerTransform.FromMatrix(m.Layer.MaskMatrix, m.Layer.Mask!.Width, m.Layer.Mask.Height), m.Start));

    /// <summary>Record equality compares the distort array by reference, so it is compared separately.</summary>
    public static bool Same(LayerTransform a, LayerTransform b) =>
        a with { Distort = null } == b with { Distort = null }
        && (a.Distort ?? []).AsSpan().SequenceEqual(b.Distort ?? []);

    private static float[] ScaleDistort(float[] distort, double sx, double sy, bool flipX = false, bool flipY = false)
    {
        if (distort.Length != 8) return distort;
        var result = new float[8];
        for (int i = 0; i < 4; i++)
        {
            var index = i ^ (flipX ? 1 : 0) ^ (flipY ? 3 : 0);
            result[i * 2] = (float)(distort[index * 2] * (flipX ? -sx : sx));
            result[i * 2 + 1] = (float)(distort[index * 2 + 1] * (flipY ? -sy : sy));
        }
        return result;
    }

    /// <summary>Moves one corner freely (Ctrl-drag) on the selected frame.</summary>
    public void DistortCorner(int corner, SKPoint point) => DistortCorner(corner, point, perspective: false, snapTolerance: 0);

    /// <summary>In perspective mode the other end of the dragged edge moves by the opposite offset.</summary>
    public (float? SnapX, float? SnapY) DistortCorner(int corner, SKPoint point, bool perspective, float snapTolerance,
        bool keepConvex = false, SKPoint? pointerStart = null, bool skew = false)
    {
        if (layers.Count == 0 || session.Transform != this) return default;
        var original = DistortionStartCorners();
        if (pointerStart is { } press) point = original[corner] + (point - press);
        var target = (SKPoint[])original.Clone();
        (float? SnapX, float? SnapY) guides;
        if (perspective || skew)
        {
            var start = original[corner];
            var across = original[corner ^ 1] - start;
            var down = original[corner ^ 3] - start;
            var acrossOffset = ProjectOnto(point - start, across);
            var downOffset = ProjectOnto(point - start, down);
            var alongWidth = acrossOffset.LengthSquared >= downOffset.LengthSquared;
            var opposite = corner ^ (alongWidth ? 1 : 3);
            var edge = alongWidth ? across : down;
            var offset = alongWidth ? acrossOffset : downOffset;
            var (snapped, x, y) = SnapHandle(start + offset, snapTolerance, edge);
            var length = edge.Length;
            if (perspective && length > 0)
            {
                // The paired corners must leave an edge for the perspective transform to map.
                var fraction = ((snapped.X - start.X) * edge.X + (snapped.Y - start.Y) * edge.Y) / edge.LengthSquared;
                var limit = MathF.Max(0, (length - 1) / (2 * length));
                if (fraction > limit) (snapped, x, y) = (start + new SKPoint(edge.X * limit, edge.Y * limit), null, null);
            }
            target[corner] = snapped;
            if (perspective) target[opposite] -= snapped - start;
            guides = (x, y);
        }
        else
        {
            var (snapped, x, y) = SnapHandle(point, snapTolerance);
            target[corner] = snapped;
            guides = (x, y);
        }
        return ApplyDistortion(original, target, keepConvex) ? guides : default;
    }

    /// <summary>Moves both corners of an edge by the same document-space offset.</summary>
    public (float? SnapX, float? SnapY) DistortEdge(TransformHandle handle, SKPoint offset, bool skew, bool fromCenter,
        float snapTolerance, bool keepConvex = false)
    {
        if (session.Transform != this) return default;
        var first = handle switch
        {
            TransformHandle.Top => 0, TransformHandle.Right => 1, TransformHandle.Bottom => 2, TransformHandle.Left => 3,
            _ => throw new ArgumentOutOfRangeException(nameof(handle))
        };
        var second = (first + 1) % 4;
        var original = DistortionStartCorners();
        var edge = original[second] - original[first];
        var midpoint = original[first] + new SKPoint(edge.X / 2, edge.Y / 2);
        if (skew) offset = ProjectOnto(offset, edge);
        var (snapped, x, y) = SnapHandle(midpoint + offset, snapTolerance, skew ? edge : null);
        var target = (SKPoint[])original.Clone();
        offset = snapped - midpoint;
        target[first] += offset;
        target[second] += offset;
        if (fromCenter)
        {
            target[(first + 2) % 4] -= offset;
            target[(first + 3) % 4] -= offset;
        }
        return ApplyDistortion(original, target, keepConvex) ? (x, y) : default;
    }

    private static SKPoint ProjectOnto(SKPoint offset, SKPoint edge)
    {
        var along = edge.LengthSquared > 0 ? (offset.X * edge.X + offset.Y * edge.Y) / edge.LengthSquared : 0;
        return new SKPoint(along * edge.X, along * edge.Y);
    }

    private SKPoint[] DistortionStartCorners()
    {
        if (startQuad != null) return (SKPoint[])startQuad.Clone();
        if (hasFrameOverride || layers.Count != 1) return FrameCorners(StartFrame, StartRotation);
        var (layer, start) = layers[0];
        var pixels = layer.SourceSize;
        return DistortionSourceCorners(SourceBounds(layer, pixels), start).Select(start.Matrix(pixels.Width, pixels.Height).MapPoint).ToArray();
    }

    private SKRectI SourceBounds(Layer layer, SKSizeI pixels) =>
        maskTarget != null ? new(0, 0, pixels.Width, pixels.Height) : layer.ControlSourceBounds;

    private static SKPoint[] DistortionSourceCorners(SKRectI source, LayerTransform start)
    {
        // Controls stay in geometric order when the source has been flipped.
        float l = start.FlipHorizontal ? source.Right : source.Left, r = start.FlipHorizontal ? source.Left : source.Right;
        float t = start.FlipVertical ? source.Bottom : source.Top, b = start.FlipVertical ? source.Top : source.Bottom;
        return [new(l, t), new(r, t), new(r, b), new(l, b)];
    }

    private bool ApplyDistortion(SKPoint[] original, SKPoint[] target, bool keepConvex)
    {
        var before = Area();
        var unchanged = original.AsSpan().SequenceEqual(target);
        if (!unchanged && keepConvex && !CanMapDistortion(original, target)) return false;
        if (hasFrameOverride || layers.Count != 1 || masks.Count > 0)
        {
            var from = Geometry.RectToQuad(1, 1, original);
            if (!from.TryInvert(out var inverse)) return false;
            var delta = inverse.PostConcat(Geometry.RectToQuad(1, 1, target));
            if (hasFrameOverride || layers.Count != 1)
            {
                foreach (var (item, initial) in layers)
                {
                    var pixels = item.SourceSize;
                    item.Transform = unchanged ? initial
                        : LayerTransform.FromMatrix(initial.Matrix(pixels.Width, pixels.Height).PostConcat(delta), pixels.Width, pixels.Height);
                }
                overrideCorners = unchanged ? startQuad : target;
            }
            foreach (var (owner, initial) in masks)
            {
                var mask = owner.Mask!;
                var placement = initial.Matrix(mask.Width, mask.Height);
                owner.PlaceMask(unchanged ? placement : placement.PostConcat(delta));
            }
        }
        if (!hasFrameOverride && layers.Count == 1) ApplyLayerDistortion(original, target, unchanged);
        SyncMask();
        session.Invalidate(Geometry.Union(before, Area()));
        return true;
    }

    private bool CanMapDistortion(SKPoint[] original, SKPoint[] target)
    {
        // A crossed or collapsed edge gives a homography whose horizon cuts through the image.
        // Keep the last valid preview, including when the transparent padding extends past the frame.
        for (var i = 0; i < 4; i++)
        {
            var a = target[(i + 1) % 4] - target[i];
            var b = target[(i + 2) % 4] - target[(i + 1) % 4];
            if (!(a.LengthSquared >= 1 && a.X * b.Y - a.Y * b.X >= 1)) return false;
        }
        if (!Geometry.RectToQuad(1, 1, original).TryInvert(out var inverse)) return false;
        var delta = inverse.PostConcat(Geometry.RectToQuad(1, 1, target));
        foreach (var (layer, start) in layers)
        {
            var pixels = layer.SourceSize;
            var size = layer.HasWarp ? layer.WarpBounds : SKRect.Create(pixels.Width, pixels.Height);
            var margin = layer.EffectMargin;
            size.Inflate(margin, margin);
            if (!Geometry.HasProjectiveCoverage(start.Matrix(pixels.Width, pixels.Height).PostConcat(delta), size)) return false;
        }
        foreach (var (owner, initial) in masks)
        {
            var mask = owner.Mask!;
            if (!Geometry.HasProjectiveCoverage(initial.Matrix(mask.Width, mask.Height).PostConcat(delta),
                SKRect.Create(mask.Width, mask.Height))) return false;
        }
        return true;
    }

    private void ApplyLayerDistortion(SKPoint[] original, SKPoint[] target, bool unchanged)
    {
        var (layer, start) = layers[0];
        if (unchanged) { layer.Transform = start; return; }
        var pixels = layer.SourceSize;
        var source = SourceBounds(layer, pixels);
        var unrotate = SKMatrix.CreateRotationDegrees((float)-start.Rotation, start.Center.X, start.Center.Y);
        if (source == new SKRectI(0, 0, pixels.Width, pixels.Height))
        {
            // Preserve exact offsets of untouched corners when the source already fills its controls.
            var offsets = (float[])(start.Distort ?? new float[8]).Clone();
            for (var i = 0; i < 4; i++)
            {
                if (target[i] == original[i]) continue;
                SetOffset(offsets, i, unrotate.MapPoint(target[i]));
            }
            layer.Transform = start with { Distort = offsets.All(v => Math.Abs(v) < .01f) ? null : offsets };
            return;
        }
        var corners = DistortionSourceCorners(source, start);
        var matrix = SKMatrix.CreateTranslation(-corners[0].X, -corners[0].Y)
            .PostConcat(Geometry.RectToQuad(corners[2].X - corners[0].X, corners[2].Y - corners[0].Y, target));
        var full = DistortionSourceCorners(new SKRectI(0, 0, pixels.Width, pixels.Height), start);
        var distort = new float[8];
        for (var i = 0; i < 4; i++) SetOffset(distort, i, unrotate.MapPoint(matrix.MapPoint(full[i])));
        layer.Transform = start with { Distort = distort.All(v => Math.Abs(v) < 0.01f) ? null : distort };

        void SetOffset(float[] offsets, int i, SKPoint p)
        {
            offsets[i * 2] = p.X - (float)(start.X + (i is 1 or 2 ? start.Width : 0));
            offsets[i * 2 + 1] = p.Y - (float)(start.Y + (i is 2 or 3 ? start.Height : 0));
        }
    }
}

public sealed partial class EditorSession
{
    public TransformEdit? Transform { get; private set; }
    public Layer? IndependentMaskTarget => IsEditingMask && !IsEditingAlphaChannel && !IsEditingSmartFilterMask && ActiveLayer is { MaskLinked: false, Mask: not null } layer && !PositionLocked(layer) ? layer : null;
    public LayerTransform EditingControlTransform(Layer layer) => IsEditingChannel && (layer == ChannelControlLayer || layer == ActiveLayer) ? ChannelControlTransform : IndependentMaskTarget == layer
        ? layer.MaskTransform ?? LayerTransform.FromMatrix(layer.MaskMatrix, layer.Mask!.Width, layer.Mask.Height) : layer.ControlTransform;

    /// <summary>The raster layers a transform applies to: the selection, including everything inside selected folders.</summary>
    public List<Layer> TransformTargets() => IsEditingChannel ? ChannelControlLayer is { } channel ? [channel] : []
        : CollectTransformTargets(null);

    private List<Layer> CollectTransformTargets(List<Layer>? maskOwners)
    {
        var targets = new List<Layer>();
        Collect(document.Layers, parentSelected: false);
        return targets;

        void Collect(List<Layer> siblings, bool parentSelected)
        {
            foreach (var layer in siblings)
            {
                if (layer.Locks.HasFlag(LayerLocks.Position)) continue;
                var selected = parentSelected || document.SelectedLayerIds.Contains(layer.Id);
                if (layer.Children.Count > 0) Collect(layer.Children, selected);
                if (!selected) continue;
                if (layer.HasPixels) targets.Add(layer);
                else if (layer.Mask != null && layer.MaskLinked) maskOwners?.Add(layer);
            }
        }
    }

    public TransformEdit? BeginTransform(string name = "Transform", bool duplicate = false)
    {
        if (IsEditingChannel) return BeginChannelTransform(name, duplicate);
        var maskOwners = new List<Layer>();
        var targets = CollectTransformTargets(maskOwners);
        var maskTarget = IndependentMaskTarget;
        if (targets.Count == 0 && maskOwners.Count == 0 && maskTarget == null) return null;
        if (maskTarget != null) duplicate = false;
        Begin(duplicate ? "Duplicate and Move" : name);
        if (duplicate)
        {
            InsertLayerCopies(SelectedRoots());
            maskOwners.Clear();
            targets = CollectTransformTargets(maskOwners);
        }
        Transform = new TransformEdit(this, targets, maskTarget == null ? maskOwners : [], maskTarget) { CreatedCopies = duplicate };
        if (duplicate) { InvalidateAll(); LayersChanged?.Invoke(); }
        return Transform;
    }

    public void CommitTransform()
    {
        try { CompleteTransform(null); }
        catch
        {
            // Rendering a live cache can fail after an earlier layer has already
            // been updated. The whole draft must roll back together.
            if (FreeTransform != null) CancelTransform();
            throw;
        }
    }

    private void CompleteTransform(TransformRecipe? repeated, bool meshChanged = false)
    {
        if (EndChannelTransform(keep: true)) return;
        if (FreeTransform != null && WarpEdit != null) LeaveTransformWarp();
        if (Transform == null) return;
        var free = FreeTransform;
        var original = free?.Initial ?? Transform;
        var geometryChanged = original.HasChanges;
        meshChanged |= free?.WarpChanged == true;
        var changed = geometryChanged || meshChanged;
        var recipe = repeated ?? (changed && !IsEditingMask && original.TryGetChange(out var change)
            ? new TransformRecipe(change, new(original.StartFrame.MidX, original.StartFrame.MidY), free?.ScaleStyles == true,
                free?.WarpChanged == true ? new WarpChange(free.OriginalWarp, ActiveLayer?.Warp) : null,
                FixedPivot: free?.UsedFixedPivot == true)
            : null);
        var layoutMove = Transform.IsMovingAutoLayout || free?.OnlyLayoutMoves == true && !Transform.HasChanges;
        if (geometryChanged && !layoutMove && !meshChanged)
        {
            if (recipe?.ScaleStyles == true) original.ScaleLiveStyles();
            foreach (var layer in Transform.Layers)
            {
                var placement = layer.Transform;
                // Live shapes are redrawn at their new size instead of being stretched.
                if (layer.Text != null && layer.HasPixels) RescaleText(layer);
                if (layer.Shape != null && layer.HasPixels)
                {
                    int w = Math.Max(1, (int)Math.Round(layer.Transform.Width)), h = Math.Max(1, (int)Math.Round(layer.Transform.Height));
                    if ((w != layer.SourceSize.Width || h != layer.SourceSize.Height) &&
                        DocumentLimits.FitsSurface(w, h, document.WorkingDepth == ColorDepth.Sixteen ? 16 : 4))
                        ResizeShapeSource(layer, w, h);
                }
                // A live cache may round to whole pixels or reflow its text. Keep
                // the exact shared transform so the selection doesn't jump on release.
                if (Transform.Layers.Count > 1 || free != null || repeated != null) layer.Transform = placement;
            }
            if (!IsEditingMask && !IsEditingChannel)
                ReflowAfterTransform(Transform.Layers, PendingCanvas);
        }
        Transform.ReleaseMoveBackdrop();
        Transform = null;
        FreeTransform = null;
        if (changed)
        {
            var before = History.CurrentId;
            var run = original.CreatedCopies ? null : CurrentCopies;
            Commit();
            if (History.CurrentId != before)
            {
                lastTransform = recipe;
                if ((original.CreatedCopies || run != null) && recipe is { Warp: null } && !layoutMove)
                    RememberCopies(CombineSteps(run?.Step, recipe));
            }
        }
        else if (free != null) pendingBefore = null;
        else Cancel();
        InvalidateAll();
        LayersChanged?.Invoke();
    }

    public void CancelTransform()
    {
        if (EndChannelTransform(keep: false)) return;
        if (FreeTransform != null && WarpEdit != null)
        {
            WarpEdit.Layer.ReleaseWarpViewport();
            WarpEdit = null;
            committedWarpFrame = null;
        }
        if (Transform == null) return;
        Transform.ReleaseMoveBackdrop();
        Transform = null;
        FreeTransform = null;
        Cancel();
    }

    /// <summary>Swaps in regenerated pixels for a live layer; its mask is resampled to stay the same size as the pixels.</summary>
    private void ResizeShapeSource(Layer layer, int width, int height)
    {
        if (layer.SourceSize != new SKSizeI(width, height))
            UpdateShapeSource(layer, layer.Shape!, width, height);
        AlignLiveFrame(layer);
    }

    private static void AlignLiveFrame(Layer layer)
    {
        var pixels = layer.SourceSize;
        // Freshly drawn pixels are only sharp when they sit on the pixel grid at their own size.
        var t = layer.Transform;
        if (t.Rotation == 0 && t.Distort == null && Math.Abs(t.Width - pixels.Width) < 1 && Math.Abs(t.Height - pixels.Height) < 1)
            layer.Transform = t with { X = Math.Round(t.X), Y = Math.Round(t.Y), Width = pixels.Width, Height = pixels.Height };
        if (layer.MaskTransform == null && layer.Mask is { } mask && (mask.Width != pixels.Width || mask.Height != pixels.Height)) layer.Mask = Resample(mask, pixels.Width, pixels.Height);
    }

    /// <summary>Nudges the selected layers with the arrow keys.</summary>
    public void Nudge(int dx, int dy)
    {
        if (BeginTransform("Nudge") is not { } edit) return;
        edit.MoveBy(dx, dy);
        CommitTransform();
    }

    private const string InspectorEditName = "Transform";
    private (Guid LayerId, int Revision)? inspectorEdit;
    private (Guid LayerId, int Revision)? maskInspectorEdit;

    public void SetControlTransform(Layer layer, LayerTransform control)
    {
        if (IsEditingChannel && (layer == ChannelControlLayer || layer == ActiveLayer)) { SetChannelControlTransform(control); return; }
        if (IndependentMaskTarget == layer) { SetMaskTransform(layer, control); return; }
        var mapped = MapInspectorFrame(layer, control);
        if (IsEditingText && layer == textLayer)
        {
            // Keep placement changes inside the open text transaction. Typing retains its scale.
            if (PositionLocked(layer) || TransformEdit.Same(mapped, layer.Transform)) return;
            layer.Transform = mapped;
            InvalidateAll();
            return;
        }
        SetTransform(layer, mapped);
    }

    private static LayerTransform MapInspectorFrame(Layer layer, LayerTransform control)
    {
        var before = layer.ControlTransform;
        return TransformEdit.MapControlFrame(layer.Transform, SKRect.Create((float)before.X, (float)before.Y, (float)before.Width, (float)before.Height), before.Rotation,
            SKRect.Create((float)control.X, (float)control.Y, (float)control.Width, (float)control.Height), control.Rotation);
    }

    // Independent objects have no stored parent angle. Use their current document
    // bounds as the frame and interpret a rotation as a delta around its center.
    public LayerTransform SelectionControlFrame()
    {
        var bounds = SKRect.Empty;
        foreach (var layer in SelectedRoots())
            bounds = bounds.IsEmpty ? layer.ControlBounds : SKRect.Union(bounds, layer.ControlBounds);
        return new() { X = bounds.Left, Y = bounds.Top, Width = bounds.Width, Height = bounds.Height };
    }

    // Both inspector modes use the canvas transaction for masks, live content and undo.
    public void SetSelectedControlFrames(Func<LayerTransform, LayerTransform> change, bool together = false)
    {
        if (IsInteracting || IsEditingMask || IsEditingChannel || IsEditingText) return;
        var roots = SelectedRoots();
        if (roots.Count < 2 || roots.Any(l => !l.HasPixels || l.IsGroup || l.IsAdjustment ||
            l.PlacedGradient != null || PositionLocked(l))) return;
        var frame = together ? SelectionControlFrame() : null;
        var next = frame == null ? null : change(frame);
        if (next != null && (next == frame || next.Width <= 0 || next.Height <= 0 ||
            !double.IsFinite(next.X + next.Y + next.Width + next.Height + next.Rotation))) return;
        var individual = together ? null : roots.Select(l => (Layer: l, Next: MapInspectorFrame(l, change(l.ControlTransform)))).ToArray();
        if (individual != null && individual.All(e => TransformEdit.Same(e.Layer.Transform, e.Next))) return;
        if (BeginTransform(InspectorEditName) is not { } edit) return;
        try
        {
            if (frame == null || next == null)
            {
                foreach (var (layer, placement) in individual!) layer.Transform = placement;
            }
            else if (next.Width == frame.Width && next.Height == frame.Height && next.Rotation == 0)
                edit.MoveBy((float)(next.X - frame.X), (float)(next.Y - frame.Y));
            else
                edit.Set(SKRect.Create((float)next.X, (float)next.Y, (float)next.Width, (float)next.Height), next.Rotation);
            CommitTransform();
        }
        catch
        {
            CancelTransform();
            throw;
        }
    }

    public void SetMaskTransform(Layer layer, LayerTransform transform)
    {
        if (layer.Mask == null || PositionLocked(layer)) return;
        if (!new[] { transform.X, transform.Y, transform.Width, transform.Height, transform.Rotation }.All(double.IsFinite)
            || transform.Width <= 0 || transform.Height <= 0 || transform.Distort is { } distort && (distort.Length != 8 || !distort.All(float.IsFinite)))
            throw new ArgumentException("A mask transform must be finite and have a positive size.", nameof(transform));
        var before = !layer.MaskLinked && layer.MaskTransform != null ? layer.MaskTransform : LayerTransform.FromMatrix(layer.MaskMatrix, layer.Mask.Width, layer.Mask.Height);
        if (TransformEdit.Same(before, transform)) return;
        Apply("Transform Layer Mask", () =>
        {
            if (!layer.MaskLinked) layer.MaskTransform = transform;
            else layer.PlaceMask(transform.Matrix(layer.Mask.Width, layer.Mask.Height));
        });
        if (maskInspectorEdit is { } last && last.LayerId == layer.Id && last.Revision == Revision - 1) FoldLastStep("Transform Layer Mask");
        maskInspectorEdit = (layer.Id, Revision);
        InvalidateAll(); LayersChanged?.Invoke();
    }

    /// <summary>
    /// Sets exact values from the transform inspector. Every keystroke in a field, and every pixel of a drag on its
    /// label, is a change of its own, so a run of them on one layer undoes as one step.
    /// </summary>
    public void SetTransform(Layer layer, LayerTransform transform)
    {
        if (!layer.HasPixels || PositionLocked(layer) || TransformEdit.Same(transform, layer.Transform)) return;
        Apply(InspectorEditName, () =>
        {
            layer.Transform = transform;
            if (layer.Text != null) RescaleText(layer);
            if (layer.Shape != null)
            {
                int width = Math.Max(1, (int)Math.Round(transform.Width)), height = Math.Max(1, (int)Math.Round(transform.Height));
                ResizeShapeSource(layer, width, height);
            }
            ReflowLayoutAncestors(layer);
        });
        // Exactly one revision on: the commit above, with no other edit (or undo) between the two changes.
        if (inspectorEdit is { } last && last.LayerId == layer.Id && last.Revision == Revision - 1) FoldLastStep(InspectorEditName);
        inspectorEdit = (layer.Id, Revision);
        InvalidateAll();
        LayersChanged?.Invoke();
    }
}
