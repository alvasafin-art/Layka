using Layka.Editing;
using Layka.Rendering;
using Layka.Selections;
using SkiaSharp;

namespace Layka.Vision;

/// <summary>BiRefNet sees foreground, not the prompt. Use its opacity only where it
/// separates the two sides of the selected instance's boundary.</summary>
internal static class ObjectEdgeRefinement
{
    private static readonly ObjectEdgeCache cache = new();
    internal static void ClearCache() => cache.Clear();

    internal static SKBitmap Refine(SKBitmap image, SKBitmap prior, ObjectSelectionProfile profile, CancellationToken token)
        => cache.GetOrCompute(image, prior, profile, () => Compute(image, prior, profile, token), token);

    private static SKBitmap Compute(SKBitmap image, SKBitmap prior, ObjectSelectionProfile profile, CancellationToken token)
    {
        var radius = profile switch
        {
            ObjectSelectionProfile.HairAndFur => 18,
            ObjectSelectionProfile.FineDetailsAndText => 2,
            _ => 5
        };
        // Leave an extra ring for validation. Otherwise TrimapMatting already forced
        // both sides to their expected values and a leaking matte appears valid.
        using var proposal = TrimapMatting.Refine(image, prior, radius + 2, cancellation: token,
            fineDetail: profile == ObjectSelectionProfile.HairAndFur);
        return Constrain(image, prior, proposal, radius, token);
    }

    internal static SKBitmap Constrain(SKBitmap image, SKBitmap prior, SKBitmap proposal, int radius, CancellationToken token)
    {
        using var anchors = AlphaMatting.Trimap(prior, radius);
        using var weight = ConflictWeights(anchors, proposal, radius, token);
        var known = anchors.GetPixelSpan();
        var weights = weight.GetPixelSpan();
        using var marks = Pixels.NewMask(prior.Width, prior.Height);
        var hints = marks.GetPixelSpan();
        for (var y = 0; y < prior.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = 0; x < prior.Width; x++)
                if (weights[y * weight.RowBytes + x] > 0 && known[y * anchors.RowBytes + x] == 128)
                    hints[y * marks.RowBytes + x] = (byte)MattingMark.Unknown;
        }

        // At an occlusion the neural matte has no evidence for the separating
        // edge. Solve from local RGB with the prompted foreground/background fixed.
        var area = SelectionMask.Bounds(marks);
        if (!area.IsEmpty)
        {
            // A 3x3 matting window couples a pixel to neighbours up to two pixels away.
            area.Inflate(2, 2);
            area = SKRectI.Intersect(area, image.Info.Rect);
        }
        using var local = area.IsEmpty ? null : SolveConflict(image, prior, marks, area, token);
        var result = Pixels.Clone(prior);
        try
        {
            var output = result.GetPixelSpan();
            var alpha = proposal.GetPixelSpan();
            var rgb = local == null ? default : local.GetPixelSpan();
            for (var y = 0; y < prior.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = 0; x < prior.Width; x++)
                {
                    if (known[y * anchors.RowBytes + x] != 128) continue;
                    var i = y * result.RowBytes + x;
                    var w = weights[y * weight.RowBytes + x];
                    var predicted = alpha[y * proposal.RowBytes + x];
                    if (w == 0 || local == null) { output[i] = predicted; continue; }
                    // Suppress faint halos from the linear solve while preserving subpixel coverage.
                    var a = rgb[(y - area.Top) * local.RowBytes + x - area.Left] / 255f;
                    var coverage = a * a / (a * a + (1 - a) * (1 - a));
                    output[i] = (byte)MathF.Round(w * coverage + (255 - w) * predicted / 255f);
                }
            }
            Pixels.Invalidate(result);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    private static SKBitmap SolveConflict(SKBitmap image, SKBitmap prior, SKBitmap marks, SKRectI area, CancellationToken token)
    {
        using var guide = Pixels.Subset(image, area);
        using var mask = Pixels.Subset(prior, area);
        using var edits = Pixels.Subset(marks, area);
        return AlphaMatting.Refine(guide, mask, 0, edits, token);
    }

    private static SKBitmap ConflictWeights(SKBitmap anchors, SKBitmap proposal, int radius, CancellationToken token)
    {
        using var conflict = Pixels.NewMask(anchors.Width, anchors.Height);
        var known = anchors.GetPixelSpan();
        var alpha = proposal.GetPixelSpan();
        var rejected = conflict.GetPixelSpan();
        for (var y = 0; y < anchors.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = 0; x < anchors.Width; x++)
            {
                var expected = known[y * anchors.RowBytes + x];
                if (expected != 128 && (expected >= 128) != (alpha[y * proposal.RowBytes + x] >= 128))
                    rejected[y * conflict.RowBytes + x] = 255;
            }
        }
        // A contradiction on either side invalidates this cross-section (two radii).
        using var band = SelectionMask.Expand(conflict, 2 * radius);
        return SelectionMask.Feather(band, radius);
    }
}
