using SkiaSharp;

namespace Layka.Editing;

public sealed partial class TransformEdit
{
    private SnapIndex? snaps;
    private SKRect? moveBounds;
    private SnapIndex Snaps => snaps != null && snaps.View == session.View ? snaps
        : snaps = new SnapIndex(session, MovingLayerIds);

    private (SKPoint Point, float? X, float? Y) SnapHandle(SKPoint point, float tolerance, SKPoint? direction = null)
        => !session.View.Snap || tolerance <= 0 ? (point, null, null) : Snaps.Handle(point, tolerance, direction);

    public (float Dx, float Dy, float? X, float? Y) SnapMove(float dx, float dy, float tolerance)
        => !session.View.Snap || tolerance <= 0 ? (dx, dy, null, null)
            : Snaps.Move(moveBounds ??= InitialBounds(), dx, dy, tolerance);

    private SKRect InitialBounds()
    {
        if (startQuad != null || !hasFrameOverride && layers.Count == 1 && layers[0].Start.Distort != null)
        {
            var corners = DistortionStartCorners();
            return new(corners.Min(p => p.X), corners.Min(p => p.Y), corners.Max(p => p.X), corners.Max(p => p.Y));
        }
        return StartRotation == 0 ? StartFrame :
            SKMatrix.CreateRotationDegrees((float)StartRotation, StartFrame.MidX, StartFrame.MidY).MapRect(StartFrame);
    }
}

/// <summary>Stationary targets sorted once per gesture for logarithmic lookups on large documents.</summary>
public sealed class SnapIndex
{
    public ViewOptions View { get; }
    private readonly (List<float> Xs, List<float> Ys) targets;

    public SnapIndex(EditorSession session, IReadOnlySet<Guid>? moving = null, bool includeCenters = true)
    {
        View = session.View;
        targets = session.SnapTargets(moving, includeCenters);
        targets.Xs.Sort();
        targets.Ys.Sort();
    }

    private static float? Nearest(List<float> positions, float point, float distance)
    {
        var index = positions.BinarySearch(point);
        if (index >= 0) return positions[index];
        index = ~index;
        if (index > 0 && (index == positions.Count || point - positions[index - 1] <= positions[index] - point))
            --index;
        return index < positions.Count && Math.Abs(positions[index] - point) <= distance ? positions[index] : null;
    }

    public (SKPoint Point, float? X, float? Y) Handle(SKPoint point, float tolerance, SKPoint? direction = null)
    {
        if (!View.Snap || tolerance <= 0) return (point, null, null);
        return EditorSession.SnapAlong(point, tolerance, direction,
            d => Nearest(targets.Xs, point.X, d), d => Nearest(targets.Ys, point.Y, d));
    }

    public (float Dx, float Dy, float? X, float? Y) Move(SKRect box, float dx, float dy, float tolerance, bool includeBoxCenters = true)
    {
        if (!View.Snap || tolerance <= 0) return (dx, dy, null, null);
        var x = SnapAxis(targets.Xs, includeBoxCenters ? [box.Left, box.MidX, box.Right] : [box.Left, box.Right], ref dx);
        var y = SnapAxis(targets.Ys, includeBoxCenters ? [box.Top, box.MidY, box.Bottom] : [box.Top, box.Bottom], ref dy);
        return (dx, dy, x, y);

        float? SnapAxis(List<float> positions, ReadOnlySpan<float> edges, ref float offset)
        {
            float best = tolerance, change = 0;
            float? line = null;
            foreach (var edge in edges)
            {
                var point = edge + offset;
                if (Nearest(positions, point, best) is not { } target || Math.Abs(target - point) >= best) continue;
                change = target - point;
                best = Math.Abs(change);
                line = target;
            }
            offset += change;
            return line;
        }
    }
}
