using Layka.Editing;
using Layka.Rendering;
using Layka.Selections;
using SkiaSharp;

namespace Layka.Vision;

/// <summary>Resolve the prompted instance before estimating opacity. Work on the
/// accepted crop's grid until placing the result back into the document.</summary>
internal static class LocalObjectSelection
{
    internal static SKBitmap? Build(SKBitmap source, SKPointI? point, SKRectI? box,
        ObjectSelectionProfile profile, IProgress<string>? progress, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var bounds = source.Info.Rect;
        var fine = profile == ObjectSelectionProfile.FineDetailsAndText;
        if (point is { } hit)
        {
            if (new PixelBuffer(source).Read(hit.X, hit.Y).A == 0) return null;
            if (fine)
            {
                var detail = GraphicSelection.AtPoint(source, hit, cancellation)
                    ?? RepeatedDetailSelection.AtPoint(source, hit, cancellation);
                if (detail != null) return detail;
            }

            progress?.Report("Selecting with MagicTouch…");
            using var instance = FindInstance(source, hit,
                (image, seed, _, token) => LocalSelectionRuntime.Segment(image, seed, null, token, crop: image != source),
                cancellation, out var context, overlap: LocalSelectionRuntime.CanOverlap);
            if (instance == null) return null;
            using var crop = context == bounds ? null : Pixels.Subset(source, context);
            return Finish(crop ?? source, instance, context, new(hit.X - context.Left, hit.Y - context.Top));
        }

        if (box is not { } requested) return null;
        var area = PromptSegmentation.SearchArea(bounds, requested);
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            using var cropped = area == bounds ? null : Pixels.Subset(source, area);
            var image = cropped ?? source;
            var frame = requested;
            frame.Offset(-area.Left, -area.Top);

            using var graphics = fine ? GraphicSelection.FromBox(image, frame, cancellation) : null;
            using var letters = fine && requested != bounds ? DisplayLettering.Repair(image, frame, graphics, cancellation) : null;
            if (letters != null) return PromptSegmentation.Place(letters, area, bounds);

            progress?.Report("Selecting with MagicTouch…");
            using var picked = LocalSelectionRuntime.Segment(image, null, frame, cancellation, crop: cropped != null);
            if (area != bounds && PromptSegmentation.TouchesCrop(SelectionMask.Bounds(picked), area, bounds))
            {
                area = bounds;
                continue;
            }
            using var bounded = frame != image.Info.Rect
                ? LocalSelectionGeometry.ConstrainBox(image, picked, frame, cancellation) : null;
            using var caption = fine && requested != bounds ? CaptionSelection.Recover(image, picked, frame, cancellation) : null;
            if (caption != null) return PromptSegmentation.Place(caption, area, bounds);
            var prior = bounded ?? picked;
            if (SelectionMask.Bounds(prior, 128).IsEmpty)
                return graphics != null ? PromptSegmentation.Place(graphics, area, bounds) : null;
            return Finish(image, prior, area, null);
        }

        SKBitmap Finish(SKBitmap image, SKBitmap prior, SKRectI region, SKPointI? anchor)
        {
            if (!LocalSelectionRuntime.CanMatte) return PromptSegmentation.Place(prior, region, bounds);

            progress?.Report("Refining object edges…");
            using var matte = ObjectEdgeRefinement.Refine(image, prior, profile, cancellation);
            var lostPoint = anchor is { } p && matte.GetPixel(p.X, p.Y).Alpha < 128;
            var output = !lostPoint && LocalSelectionGeometry.Agrees(prior, matte, cancellation) ? matte : prior;
            return PromptSegmentation.Place(output, region, bounds);
        }
    }

    internal static SKBitmap? FindInstance(SKBitmap source, SKPointI hit,
        Func<SKBitmap, SKPointI?, SKRectI?, CancellationToken, SKBitmap> segment,
        CancellationToken token, out SKRectI context, bool overlap = false)
    {
        // Start with threefold magnification. An instance running off an artificial
        // edge needs the full scene. Real image edges are valid.
        var bounds = source.Info.Rect;
        var radius = Math.Max(64, Math.Max(bounds.Width, bounds.Height) / 6);
        context = SKRectI.Intersect(bounds, new(hit.X - radius, hit.Y - radius, hit.X + radius, hit.Y + radius));
        // Speculate only on independent handles. Always decide from the crop first,
        // even if the full-frame prediction happens to finish earlier.
        var pending = overlap && context != bounds ? Task.Run(() => segment(source, hit, null, token), token) : null;
        try
        {
            if (context != bounds)
            {
                using var crop = Pixels.Subset(source, context);
                var seed = new SKPointI(hit.X - context.Left, hit.Y - context.Top);
                using var local = segment(crop, seed, null, token);
                var instance = ObjectSelection.PromptedInstance(local, seed, token);
                if (instance != null)
                {
                    if (!PromptSegmentation.TouchesCrop(SelectionMask.Bounds(instance), context, bounds)) return instance;
                    instance.Dispose();
                }
            }
            token.ThrowIfCancellationRequested();
            context = bounds;
            var required = pending;
            pending = null;
            using var full = required == null ? segment(source, hit, null, token) : required.GetAwaiter().GetResult();
            return ObjectSelection.PromptedInstance(full, hit, token);
        }
        finally
        {
            // The snapshot is borrowed. Join even an unused prediction, without
            // letting a speculative failure invalidate a complete local result.
            if (pending != null)
            {
                try { pending.GetAwaiter().GetResult().Dispose(); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Unused full-frame prediction failed: " + error.Message); }
            }
        }
    }
}
