using Layka.Rendering;
using Layka.Selections;
using Layka.Vision;
using SkiaSharp;

namespace Layka.Editing;

public enum ObjectSelectionProfile { Normal, HairAndFur, FineDetailsAndText }

public sealed partial class EditorSession
{
    public bool CanRemoveBackground => CanEditPixels && !IsEditingMask && !IsEditingChannel && !IsInteracting &&
        ActiveLayer is { Pixels: not null } layer && !EffectiveLocks(layer).HasFlag(Layka.Model.LayerLocks.Transparency);

    public async Task<bool> RemoveBackgroundAsync(CancellationToken cancellation = default, Func<bool>? canApply = null)
    {
        if (!CanRemoveBackground || ActiveLayer is not { Pixels: { } source } layer) return false;
        BackgroundMatting.RequireModels();
        var revision = Revision;
        var history = History.CurrentId;
        var removal = await Task.Run(() =>
        {
            var grid = LocalSelectionRuntime.MatteGrid(source, cancellation);
            try
            {
                using var alpha = BackgroundMatting.Refine(source, grid, cancellation);
                return (Pixels: CutoutColors.Apply(source, alpha, cancellation), Grid: grid);
            }
            catch { grid.Dispose(); throw; }
        }, cancellation);
        using var cutout = removal.Pixels;
        using var grid = removal.Grid;
        cancellation.ThrowIfCancellationRequested();
        if (Revision != revision || History.CurrentId != history || ActiveLayer != layer ||
            layer.Pixels != source || !CanRemoveBackground || canApply?.Invoke() == false) return false;
        return ApplyBackgroundRemoval(cutout, grid);
    }

    /// <summary>Apply a completed cutout in the source layer's coordinate space as one undoable edit.</summary>
    public bool ApplyBackgroundRemoval(SKBitmap cutout) => ApplyBackgroundRemoval(cutout, null);

    private bool ApplyBackgroundRemoval(SKBitmap cutout, SKBitmap? grid)
    {
        if (!CanRemoveBackground || ActiveLayer?.Pixels is not { } pixels ||
            cutout.Width != pixels.Width || cutout.Height != pixels.Height ||
            cutout.ColorType != pixels.ColorType || cutout.AlphaType != pixels.AlphaType) return false;
        var layer = ActiveLayer!;
        var history = History.CurrentId;
        if (!BeginPreview("Remove Background")) return false;
        try
        {
            Preview(_ => (Pixels.Clone(cutout), 0, 0));
            if (grid != null) cutouts.Add(layer.Pixels!, new(layer.Id, history, new(pixels), Pixels.Clone(grid),
                previewSelection == null || previewSelection == document.Selection ? previewSelection : Pixels.Clone(previewSelection)));
            CommitPreview();
            return true;
        }
        catch { CancelPreview(); throw; }
    }

    internal static SKBitmap ApplyForegroundAlpha(SKBitmap source, SKBitmap alpha)
    {
        var cutout = Pixels.Clone(source);
        using (var canvas = new SKCanvas(cutout))
        using (var paint = new SKPaint { BlendMode = SKBlendMode.DstIn })
            canvas.DrawBitmap(alpha, 0, 0, paint);
        Pixels.Invalidate(cutout);
        return cutout;
    }

    // Selection/history snapshots share immutable coverage planes. A weak key carries
    // cutout intent through undo/redo without retaining old document-sized masks.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<SKBitmap, object> foregroundSelections = new();
    public bool HasForegroundSelection => Selection is { } mask && foregroundSelections.TryGetValue(mask, out _);

    private void SelectForeground(SKBitmap mask, SelectionMode mode, string name)
    {
        var combined = SelectionMask.Combine(Selection, mask, mode);
        if (combined != null) foregroundSelections.GetOrCreateValue(combined);
        if (combined != mask && Selection != mask) mask.Dispose();
        SetSelection(name, combined);
    }

    public async Task<bool?> SelectLocalObjectAsync(SKPointI? point, SKRectI? box, ObjectSelectionProfile profile,
        SelectionMode mode, CancellationToken cancellation = default, IProgress<string>? progress = null, Func<bool>? canApply = null,
        bool allowTransaction = false)
    {
        var bounds = document.Bounds;
        if (point is { } hit && !bounds.Contains(hit.X, hit.Y)) return null;
        if (box is { } rect) box = SKRectI.Intersect(bounds, rect);
        if (point == null && (box == null || box.Value.IsEmpty)) return null;
        var revision = Revision;
        var historyId = History.CurrentId;
        var layer = document.ActiveLayerId;
        var sampleAll = SampleAllLayers;
        var offset = ObjectEdgeOffset;
        using var snapshot = MaskRefinement.Source(document.Clone(), sampleAll);
        using var result = await Task.Run(() => LocalObjectSelection.Build(snapshot, point, box, profile, progress, cancellation), cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (revision != Revision || historyId != History.CurrentId || document.ActiveLayerId != layer ||
            SampleAllLayers != sampleAll || IsInteracting && !(allowTransaction && IsInTransaction) || canApply?.Invoke() == false) return null;
        if (result == null || SelectionMask.IsEmpty(result)) return false;
        using var adjusted = offset > 0 ? SelectionMask.Contract(result, offset) :
            offset < 0 ? SelectionMask.Expand(result, -offset) : null;
        if (offset != 0 && (adjusted == null || SelectionMask.IsEmpty(adjusted))) return false;
        SelectForeground(Pixels.Clone(adjusted ?? result), mode, "Object Selection");
        return true;
    }

    public async Task<bool?> RefineSelectionOpeningsAsync(CancellationToken cancellation = default, Func<bool>? canApply = null)
    {
        if (Selection is not { } selection || SelectionMask.Bounds(selection, 128).IsEmpty) return false;
        var revision = Revision;
        var historyId = History.CurrentId;
        var layer = document.ActiveLayerId;
        var sampleAll = SampleAllLayers;
        var foreground = HasForegroundSelection;
        using var image = MaskRefinement.Source(document.Clone(), sampleAll);
        using var result = await Task.Run(() => LocalSelectionGeometry.RefineOpenings(image, selection, cancellation), cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (Revision != revision || History.CurrentId != historyId || document.ActiveLayerId != layer ||
            SampleAllLayers != sampleAll || IsInteracting || canApply?.Invoke() == false) return null;
        if (result == null) return false;
        if (foreground) SelectForeground(Pixels.Clone(result), SelectionMode.Replace, "Refine openings");
        else Select(Pixels.Clone(result), SelectionMode.Replace, "Refine openings");
        return true;
    }
}
