using Layka.Rendering;
using SkiaSharp;

namespace Layka.Vision;

/// <summary>Runs the scene-wide depth trimap on the working grid.</summary>
internal static class WideBandDepthCoverage
{
    private static readonly string Bundle = Path.Combine(AppContext.BaseDirectory, "depth-processing");
    public static bool Enabled => File.Exists(Path.Combine(Bundle, "depth-trimap"));

    internal static SceneDepthCoverage Build(SKBitmap source, MoGeMap map, float near, float far,
        SKRectI? subjectBounds, CancellationToken cancellation)
    {
        if (!Enabled || !TrimapMatting.IsAvailable)
            return SceneDepthCoverage.Build(source, map, near, far, cancellation);
        var scale = SceneDepthCoverage.WorkingScale(source.Width, source.Height);
        var width = Math.Max(1, (int)(source.Width * scale));
        var height = Math.Max(1, (int)(source.Height * scale));
        using var display = Pixels.DisplayCopy(source);
        using var working = Pixels.NewColor(width, height);
        using (var canvas = new SKCanvas(working))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawImage(Pixels.ImageOf(display), SKRect.Create(width, height), new SKSamplingOptions(SKFilterMode.Linear));
            canvas.Flush();
        }
        using var proposal = Propose(working, subjectBounds, scale, cancellation);
        return SceneDepthCoverage.BuildNeural(working, map, near, far, proposal, cancellation);
    }

    internal static SKBitmap? Propose(SKBitmap image, SKRectI? bounds, double scale, CancellationToken cancellation)
    {
        if (bounds is { } b)
        {
            var box = new SKRectI((int)Math.Floor(b.Left * scale), (int)Math.Floor(b.Top * scale),
                (int)Math.Ceiling(b.Right * scale), (int)Math.Ceiling(b.Bottom * scale));
            box = SKRectI.Intersect(box, image.Info.Rect);
            if (box.Width >= 2 && box.Height >= 2 && LocalSelectionRuntime.CanSelect)
                return LocalSelectionRuntime.Segment(image, null, box, cancellation);
        }
        // With no usable box, use the same whole-image prior as Remove Background.
        // The depth trimap supplies its own edge refinement.
        return LocalSelectionRuntime.CanMatte ? LocalSelectionRuntime.Matte(image, cancellation) : null;
    }

}
