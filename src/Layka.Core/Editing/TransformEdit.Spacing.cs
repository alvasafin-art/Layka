using Layka.Model;
using SkiaSharp;

namespace Layka.Editing;

public readonly record struct GapGuide(SKPoint From, SKPoint To);

public sealed partial class TransformEdit
{
    private SpacingIndex? spacing;

    /// <summary>Resolve spacing and existing snap targets together. A locked axis is never adjusted.</summary>
    public (float Dx, float Dy, float? X, float? Y, GapGuide[] Gaps) SnapObjectMove(
        float dx, float dy, float tolerance, bool? horizontal)
    {
        var (x, y, lineX, lineY) = SnapMove(dx, dy, tolerance);
        if (horizontal == false) { x = dx; lineX = null; }
        if (horizontal == true) { y = dy; lineY = null; }
        if (!session.View.Snap || !session.View.SnapToLayers || tolerance <= 0 ||
            session.IsEditingChannel || session.IsEditingMask)
            return (x, y, lineX, lineY, []);

        spacing ??= new SpacingIndex(session.Document, MovingLayerIds);
        var box = moveBounds ??= InitialBounds();
        return spacing.Resolve(box, dx, dy, tolerance, horizontal, x, y, lineX, lineY);
    }
}

/// <summary>Projected stationary bounds cached for the gesture. Only immediate neighbours
/// sharing a strip of the moving object can define a spacing, never all pairs of layers.</summary>
internal sealed class SpacingIndex
{
    private readonly record struct Interval(float Start, float End, float Low, float High);
    private readonly Interval[] rows, columns;

    internal SpacingIndex(IEnumerable<SKRect> bounds)
    {
        rows = bounds.Select(b => new Interval(b.Left, b.Right, b.Top, b.Bottom)).ToArray();
        columns = bounds.Select(b => new Interval(b.Top, b.Bottom, b.Left, b.Right)).ToArray();
    }

    internal SpacingIndex(Document document, IReadOnlySet<Guid> moving) : this(LayerBounds(document, moving)) { }

    private static List<SKRect> LayerBounds(Document document, IReadOnlySet<Guid> moving)
    {
        var bounds = new List<SKRect>();
        Collect(document.Layers);
        return bounds;

        void Collect(List<Layer> layers)
        {
            foreach (var layer in layers)
            {
                if (!layer.Visible || layer.Opacity <= 0 || moving.Contains(layer.Id)) continue;
                if (layer.Children.Count > 0) Collect(layer.Children);
                if (layer.Pixels != null && layer.ControlBounds is { IsEmpty: false } b && b != (SKRect)document.Bounds)
                    bounds.Add(b);
            }
        }
    }

    internal (float Dx, float Dy, float? X, float? Y, GapGuide[] Gaps) Resolve(
        SKRect box, float dx, float dy, float tolerance, bool? horizontal,
        float x, float y, float? lineX, float? lineY, bool wholePixels = false)
    {
        var row = horizontal != false ? Find(box, dx, y, true, tolerance, wholePixels) : null;
        if (row is { } h && (lineX == null || Math.Abs(h.Position - dx) < Math.Abs(x - dx)))
            (x, lineX) = (h.Position, null);
        var column = horizontal != true ? Find(box, dy, x, false, tolerance, wholePixels) : null;
        if (column is { } v && (lineY == null || Math.Abs(v.Position - dy) < Math.Abs(y - dy)) &&
            (row is not { } match || match.Position != x || match.Overlaps(box.Top + v.Position, box.Bottom + v.Position)))
            (y, lineY) = (v.Position, null);
        if (row == null && column == null) return (x, y, lineX, lineY, []);
        var gaps = new List<GapGuide>(4);
        if (row is { } r && r.Position == x) r.AddGuides(gaps, true, box.Top + y, box.Bottom + y);
        if (column is { } c && c.Position == y && c.Overlaps(box.Left + x, box.Right + x))
            c.AddGuides(gaps, false, box.Left + x, box.Right + x);
        return (x, y, lineX, lineY, gaps.ToArray());
    }

    private readonly record struct Match(float Position, float First, float Second, float Gap, float Low, float High)
    {
        public bool Overlaps(float low, float high) => low < High && high > Low;
        public void AddGuides(List<GapGuide> lines, bool horizontal, float low, float high)
        {
            var middle = (Math.Max(low, Low) + Math.Min(high, High)) / 2;
            SKPoint At(float p) => horizontal ? new(p, middle) : new(middle, p);
            lines.Add(new(At(First), At(First + Gap)));
            lines.Add(new(At(Second), At(Second + Gap)));
        }
    }

    private Match? Find(SKRect box, float offset, float cross, bool horizontal, float tolerance, bool wholePixels)
    {
        var start = horizontal ? box.Left : box.Top;
        var end = horizontal ? box.Right : box.Bottom;
        var low = (horizontal ? box.Top : box.Left) + cross;
        var high = (horizontal ? box.Bottom : box.Right) + cross;
        Interval? left = null, right = null, previous = null, next = null;
        foreach (var b in horizontal ? rows : columns)
        {
            if (b.Low >= high || b.High <= low) continue;
            if (b.End <= start + offset)
            {
                if (left == null || b.End > left.Value.End) (previous, left) = (left, b);
                else if (previous == null || b.End > previous.Value.End) previous = b;
            }
            else if (b.Start >= end + offset)
            {
                if (right == null || b.Start < right.Value.Start) (next, right) = (right, b);
                else if (next == null || b.Start < next.Value.Start) next = b;
            }
        }
        Match? best = null;
        if (left is { } a && right is { } z)
        {
            var gap = (z.Start - a.End - (end - start)) / 2;
            Consider(a, z, a.End + gap - start, a.End, z.Start - gap, gap);
        }
        if (previous is { } p && left is { } l)
            Consider(p, l, l.End + l.Start - p.End - start, p.End, l.End, l.Start - p.End);
        if (next is { } n && right is { } r)
            Consider(r, n, r.Start - (n.Start - r.End) - end, r.Start - (n.Start - r.End), r.End, n.Start - r.End);
        return best;

        void Consider(Interval a, Interval b, float position, float first, float second, float gap)
        {
            if (wholePixels && (position != MathF.Round(position) || Math.Abs(position) > Artboard.MaxPosition)) return;
            var min = Math.Max(a.Low, b.Low);
            var max = Math.Min(a.High, b.High);
            var distance = Math.Abs(position - offset);
            if (gap <= 0 || distance >= tolerance || Math.Max(low, min) >= Math.Min(high, max) ||
                left?.End > start + position || right?.Start < end + position) return;
            tolerance = distance;
            best = new(position, first, second, gap, min, max);
        }
    }
}
