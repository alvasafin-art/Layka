using Layka.Editing;
using Layka.Rendering;
using Layka.Selections;
using SkiaSharp;

namespace Layka.Vision;

/// <summary>The prompt and the encoder always share the full document frame.</summary>
internal static class LocalObjectSelection
{
    internal static SKBitmap? Build(SKBitmap source, SKPointI? point, SKRectI? box,
        ObjectSelectionProfile profile, IProgress<string>? progress, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (point is { } hit && new PixelBuffer(source).Read(hit.X, hit.Y).A == 0) return null;
        if (point == null && box == null) return null;

        // Preserve the explicitly selected lettering tool. Normal photo selection
        // never crops, re-prompts, clips to the rectangle or re-ranks the model.
        var fine = profile == ObjectSelectionProfile.FineDetailsAndText;
        if (fine && point is { } seed)
        {
            var detail = GraphicSelection.AtPoint(source, seed, cancellation)
                ?? RepeatedDetailSelection.AtPoint(source, seed, cancellation);
            if (detail != null) return detail;
        }

        progress?.Report("Selecting with MobileSAM…");
        using var prior = LocalSelectionRuntime.Segment(source, point, point == null ? box : null, cancellation);
        if (fine && point == null && box is { } frame)
        {
            using var graphics = GraphicSelection.FromBox(source, frame, cancellation);
            if (frame != source.Info.Rect)
            {
                var letters = DisplayLettering.Repair(source, frame, graphics, cancellation)
                    ?? CaptionSelection.Recover(source, prior, frame, cancellation);
                if (letters != null) return letters;
            }
            if (graphics != null && SelectionMask.IsEmpty(prior)) return Pixels.Clone(graphics);
        }

        if (SelectionMask.IsEmpty(prior)) return null;
        progress?.Report("Refining object edges…");
        using var matte = ObjectEdgeRefinement.Refine(source, prior, profile, cancellation);
        // Keep the chosen silhouette when edge refinement loses the clicked pixel.
        return Pixels.Clone(point is { } p && matte.GetPixel(p.X, p.Y).Alpha < 128 ? prior : matte);
    }
}
