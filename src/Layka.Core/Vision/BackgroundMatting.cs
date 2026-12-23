using Layka.Rendering;
using Layka.Selections;
using SkiaSharp;

namespace Layka.Vision;

internal static class BackgroundMatting
{
    // Both networks predict on the same 1024-square grid. Compare there so the
    // boundary tolerance is independent of the layer size and aspect ratio.
    private const int Radius = 10;

    internal static SKBitmap Refine(SKBitmap source, SKBitmap grid, CancellationToken token)
    {
        using var proposal = LocalSelectionRuntime.MatteGrid(source, token);
        using var combined = Combine(grid, proposal, token);
        if (source.Width <= grid.Width && source.Height <= grid.Height)
            return LocalSelectionGeometry.ScaleForeground(combined, source);

        using var scaled = LocalSelectionGeometry.ScaleForeground(combined, source);
        using var display = Pixels.IsSrgb8(source) ? null : Pixels.DisplayCopy(source);
        var guide = display ?? source;
        using var small = Pixels.NewColor(grid.Width, grid.Height);
        using (var canvas = new SKCanvas(small))
            canvas.DrawImage(Pixels.ImageOf(guide), SKRect.Create(grid.Width, grid.Height), new SKSamplingOptions(SKFilterMode.Linear));
        using var trimap = AlphaMatting.Trimap(scaled, 2);
        return RgbGuidedMatting.Upsample(guide, small, combined, trimap, token);
    }

    internal static SKBitmap Combine(SKBitmap prior, SKBitmap proposal, CancellationToken token)
    {
        var width = prior.Width;
        var height = prior.Height;
        var first = new float[width * height];
        var second = new float[first.Length];
        var a = prior.GetPixelSpan();
        var b = proposal.GetPixelSpan();
        int original = 0, predicted = 0, shared = 0;
        for (var y = 0; y < prior.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = 0; x < prior.Width; x++)
            {
                bool inside = a[y * prior.RowBytes + x] >= 128;
                bool proposed = b[y * proposal.RowBytes + x] >= 128;
                if (inside) { first[y * width + x] = 1; original++; }
                if (proposed) { second[y * width + x] = 1; predicted++; }
                if (inside && proposed) shared++;
            }
        }
        // A missing or fragmented first pass has no useful contour. For nonempty
        // fragments require near-containment and overlap above chance level.
        var fragmented = predicted > 4 * original && shared >= .9 * original &&
            (long)shared * first.Length > (long)original * predicted;
        if (predicted > 0 && predicted < first.Length && (original == 0 || fragmented))
            return Pixels.Clone(proposal);

        // A mixed neighbourhood is the unknown band of a binary trimap. Check
        // both directions so a thin structure with no eroded core is protected too.
        var support = GuidedFilter.Box(first, width, height, Radius);
        var other = GuidedFilter.Box(second, width, height, Radius);
        token.ThrowIfCancellationRequested();
        var rejected = first; // Reuse the binary buffer once each sample has been tested.
        for (int i = 0; i < rejected.Length; i++)
            rejected[i] = Math.Abs(support[i] - second[i]) == 1 || Math.Abs(other[i] - first[i]) == 1 ? 1 : 0;

        // Keep the original along disputed contours and feather the transition.
        var conflicts = GuidedFilter.Box(rejected, width, height, 2 * Radius);
        for (int i = 0; i < conflicts.Length; i++) conflicts[i] = conflicts[i] > 0 ? 1 : 0;
        var weight = GuidedFilter.Box(conflicts, width, height, Radius);
        var result = Pixels.Clone(prior);
        try
        {
            var output = result.GetPixelSpan();
            for (var y = 0; y < prior.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = 0; x < prior.Width; x++)
                {
                    var index = y * width + x;
                    if (support[index] is 0 or 1) continue;
                    var w = weight[index];
                    var i = y * result.RowBytes + x;
                    output[i] = (byte)MathF.Round(w * output[i] + (1 - w) * b[y * proposal.RowBytes + x]);
                }
            }
            Pixels.Invalidate(result);
            return result;
        }
        catch { result.Dispose(); throw; }
    }
}
