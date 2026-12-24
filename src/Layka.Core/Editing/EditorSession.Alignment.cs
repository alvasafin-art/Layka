using Layka.Model;
using SkiaSharp;

namespace Layka.Editing;

public enum ObjectAlignment { Left, Center, Right, Top, Middle, Bottom }
public enum AlignmentReference { Canvas, SecondSelected, Selection }

public sealed partial class EditorSession
{
    public int AlignableObjectCount => SelectedRoots().Count(l => !AlignmentBounds(l).IsEmpty);
    private Guid? alignmentAnchor;

    public Layer? AlignmentAnchor => AlignableObjectCount > 1 && alignmentAnchor is { } id
        ? SelectedRoots().FirstOrDefault(layer => layer.Id == id) : null;

    public void SetAlignmentAnchor(Guid id)
    {
        if (AlignableObjectCount < 2 || !SelectedRoots().Any(layer => layer.Id == id)) return;
        alignmentAnchor = id;
        InvalidateAll();
    }

    public static SKRect AlignmentBounds(Layer root)
    {
        if (root.AutoLayout != null) return LayoutBounds(root);
        var bounds = SKRect.Empty;
        foreach (var layer in Document.Flatten([root]).Where(l => l.Pixels != null))
            bounds = bounds.IsEmpty ? layer.ControlBounds : SKRect.Union(bounds, layer.ControlBounds);
        return bounds;
    }

    public void AlignObjects(ObjectAlignment alignment, AlignmentReference reference)
    {
        FinishText();
        if (IndependentMaskTarget is { Mask: { } mask } maskLayer)
        {
            if (reference != AlignmentReference.Canvas) return;
            var t = EditingControlTransform(maskLayer); var b = t.Bounds(mask.Width, mask.Height);
            var dx = alignment switch { ObjectAlignment.Left => -b.Left, ObjectAlignment.Center => document.Width / 2f - b.MidX, ObjectAlignment.Right => document.Width - b.Right, _ => 0 };
            var dy = alignment switch { ObjectAlignment.Top => -b.Top, ObjectAlignment.Middle => document.Height / 2f - b.MidY, ObjectAlignment.Bottom => document.Height - b.Bottom, _ => 0 };
            SetMaskTransform(maskLayer, t.Translated(dx, dy)); return;
        }
        var roots = SelectedRoots().Where(l => !AlignmentBounds(l).IsEmpty).ToList();
        if (roots.Count == 0 || reference == AlignmentReference.SecondSelected && roots.Count < 2) return;
        var anchor = reference == AlignmentReference.Selection ? AlignmentAnchor : null;
        if (reference == AlignmentReference.SecondSelected)
        {
            var orderedRoots = document.SelectionOrder.Select(id => roots.FirstOrDefault(l => Document.Flatten([l]).Any(c => c.Id == id)))
                .OfType<Layer>().Distinct().ToList();
            anchor = orderedRoots.Count >= 2 ? orderedRoots[1] : roots.FirstOrDefault(l => l.Id == document.ActiveLayerId) ?? roots[0];
        }
        var target = reference == AlignmentReference.Canvas || roots.Count == 1 ? (SKRect)document.Bounds :
            anchor != null ? AlignmentBounds(anchor) : roots.Select(AlignmentBounds).Aggregate(SKRect.Union);
        var moves = new List<(Layer, float, float)>();
        foreach (var root in roots)
        {
            if (root == anchor) continue;
            var b = AlignmentBounds(root);
            float dx = alignment switch { ObjectAlignment.Left => target.Left - b.Left, ObjectAlignment.Center => target.MidX - b.MidX, ObjectAlignment.Right => target.Right - b.Right, _ => 0 };
            float dy = alignment switch { ObjectAlignment.Top => target.Top - b.Top, ObjectAlignment.Middle => target.MidY - b.MidY, ObjectAlignment.Bottom => target.Bottom - b.Bottom, _ => 0 };
            moves.Add((root, dx, dy));
        }
        MoveObjects("Align Objects", moves);
    }

    public bool CanSetObjectSpacing => !IsEditingChannel && !IsEditingMask &&
        SelectedRoots() is { Count: >= 2 } roots && roots.All(l => !AlignmentBounds(l).IsEmpty &&
            !PositionLocked(l) && !Document.Flatten([l]).Any(c => c.Locks.HasFlag(LayerLocks.Position)) && !InLayout(l));

    private bool InLayout(Layer layer)
    {
        for (var parent = document.ParentOf(layer.Id); parent != null; parent = document.ParentOf(parent.Id))
            if (parent.AutoLayout != null) return true;
        return false;
    }

    public void DistributeObjectGaps(bool horizontal, float? spacing = null)
    {
        FinishText();
        if (IndependentMaskTarget != null) return;
        var ordered = SelectedRoots().Select(l => (Layer: l, Bounds: AlignmentBounds(l))).Where(p => !p.Bounds.IsEmpty)
            .OrderBy(p => horizontal ? p.Bounds.Left : p.Bounds.Top).ToList();
        if (ordered.Count < (spacing.HasValue ? 2 : 3)) return;
        // Exact spacing keeps the first object fixed. Never leave a partly arranged row.
        if (spacing is { } requested && (!float.IsFinite(requested) || Math.Abs(requested) > DocumentLimits.MaxSide ||
            !CanSetObjectSpacing)) return;
        var span = horizontal ? ordered[^1].Bounds.Right - ordered[0].Bounds.Left : ordered[^1].Bounds.Bottom - ordered[0].Bounds.Top;
        var gap = spacing ?? (span - ordered.Sum(p => horizontal ? p.Bounds.Width : p.Bounds.Height)) / (ordered.Count - 1);
        var position = horizontal ? ordered[0].Bounds.Right : ordered[0].Bounds.Bottom;
        var moves = new List<(Layer, float, float)>();
        var end = spacing.HasValue ? ordered.Count : ordered.Count - 1;
        for (var i = 1; i < end; i++)
        {
            position += gap;
            var p = ordered[i];
            var delta = position - (horizontal ? p.Bounds.Left : p.Bounds.Top);
            moves.Add((p.Layer, horizontal ? delta : 0, horizontal ? 0 : delta));
            position += horizontal ? p.Bounds.Width : p.Bounds.Height;
        }
        MoveObjects(horizontal ? "Distribute Horizontal Gaps" : "Distribute Vertical Gaps", moves);
    }

    private void MoveObjects(string name, List<(Layer Root, float X, float Y)> moves)
    {
        moves.RemoveAll(m => Document.Flatten([m.Root]).Any(PositionLocked));
        if (IsInteracting || moves.All(m => Math.Abs(m.X) < .0001 && Math.Abs(m.Y) < .0001)) return;
        Begin(name);
        foreach (var (root, x, y) in moves)
        {
            var all = Document.Flatten([root]).ToList();
            Transform = new TransformEdit(this, all.Where(l => l.Pixels != null).ToList(), all.Where(l => l.Pixels == null && l.Mask != null && l.MaskLinked).ToList());
            Transform.MoveBy(x, y, root);
            Transform = null;
        }
        Commit(); InvalidateAll(); LayersChanged?.Invoke();
    }
}
