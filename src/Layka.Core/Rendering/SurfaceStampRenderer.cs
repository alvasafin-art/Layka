using System.Numerics;
using Layka.Editing;
using Layka.Model;
using Layka.Vision;
using SkiaSharp;

namespace Layka.Rendering;

internal static class SurfaceStampRenderer
{
    public static WarpedPixels Render(SKBitmap texture, SKRectI canvasBounds, bool interactive,
        SurfaceStamp stamp, float angle, MoGeMap map, SKBitmap? photo = null)
    {
        var geometry = StampGeometry.For(map).Level(interactive);
        var projection = StampProjection.Fit(geometry, stamp, angle);
        var frame = stamp.Frame.Matrix;
        if (projection == null || !frame.TryInvert(out var inverse))
            return new(Pixels.NewLike(texture, 1, 1), new(0, 0, 1, 1));
        float span = stamp.Span, height = span / stamp.Aspect;
        var center = new Vector2(stamp.Center.X, stamp.Center.Y);
        var patch = projection.Footprint;
        if (patch.IsEmpty) return new(Pixels.NewLike(texture,1,1),new(0,0,1,1));
        var domain = new SKRect(.5f + (patch.Left - center.X) / span, .5f + (patch.Top - center.Y) / height,
            .5f + (patch.Right - center.X) / span, .5f + (patch.Bottom - center.Y) / height);
        // A manually edited perspective frame may have a pole outside the artwork itself.
        var extent = Geometry.HasProjectiveCoverage(frame, domain) ? frame.MapRect(domain) : (SKRect)canvasBounds;
        extent.Intersect((SKRect)canvasBounds);
        var bounds = extent.IsEmpty ? new SKRectI(0, 0, 1, 1) : Geometry.RoundOut(extent);
        // Keep the document and the layer placement at native size. Only the temporary
        // stamp raster is cheaper to sample and shade while the pointer is moving.
        float density = interactive ? Math.Clamp(320f / Math.Max(bounds.Width, bounds.Height), .5f, 1f) : 1f;
        int w = Math.Max(1, (int)MathF.Ceiling(bounds.Width * density));
        int h = Math.Max(1, (int)MathF.Ceiling(bounds.Height * density));
        float stepX = (float)bounds.Width / w, stepY = (float)bounds.Height / h;
        if (!DocumentLimits.FitsSurface(w, h, texture.BytesPerPixel)) throw new InvalidOperationException("The mockup exceeds the supported surface dimensions.");
        var image = Pixels.NewLike(texture, w, h);
        try
        {
            var silhouette = photo == null ? null : new StampSilhouette(photo, map, geometry);
            var source = new PixelBuffer(texture);
            var destination = new PixelBuffer(image);
            var origin = new Vector2(center.X - .5f * span, center.Y - .5f * height);
            var column = new Vector2(inverse.ScaleX * span, inverse.SkewY * height);
            var row = new Vector2(inverse.SkewX * span, inverse.ScaleY * height);
            var translation = new Vector2(inverse.TransX * span, inverse.TransY * height);
            var affine = inverse.Persp0 == 0 && inverse.Persp1 == 0 && inverse.Persp2 == 1;
            Vector2 Position(int x, int y)
            {
                float px = bounds.Left + (x + .5f) * stepX, py = bounds.Top + (y + .5f) * stepY;
                var numerator = column * px + row * py + translation;
                return origin + (affine ? numerator : numerator / (inverse.Persp0 * px + inverse.Persp1 * py + inverse.Persp2));
            }
            Parallel.For(0, h, RenderRow);
            GC.KeepAlive(photo);
            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
            void RenderRow(int y)
            {
                var p = Position(0, y);
                var sample = projection.Sample(p, silhouette);
                for (int x = 0; x < w; x++)
                {
                    var right = Position(x + 1, y);
                    var next = projection.Sample(right, silhouette);
                    var uv = sample.Uv;
                    var coverage = sample.Coverage;
                    if (coverage > 0 && uv.X is >= -.01f and <= 1.01f && uv.Y is >= -.01f and <= 1.01f)
                    {
                        var down = Position(x, y + 1);
                        var du = sample.HasCut ? sample.Derivative(right - p) : next.Uv - uv;
                        var dv = sample.HasCut ? sample.Derivative(down - p) : projection.UV(down, out _) - uv;
                        coverage *= Edge(uv.X, du.X, dv.X) * Edge(uv.Y, du.Y, dv.Y);
                        if (coverage > 0) destination.Write(x, y, Sample(source, uv) * coverage);
                    }
                    p = right; sample = next;
                }
            }
            return new(image, bounds);
        }
        catch { image.Dispose(); throw; }
    }

    private static float Edge(float uv, float dx, float dy) =>
        Math.Clamp(.5f + Math.Min(uv, 1 - uv) / Math.Max(.00001f, Math.Abs(dx) + Math.Abs(dy)), 0, 1);

    private static PixelValue Sample(PixelBuffer source, Vector2 uv)
    {
        float x = Math.Clamp(uv.X * source.Width - .5f, 0, source.Width - 1), y = Math.Clamp(uv.Y * source.Height - .5f, 0, source.Height - 1);
        int x0 = (int)x, y0 = (int)y, x1 = Math.Min(x0 + 1, source.Width - 1), y1 = Math.Min(y0 + 1, source.Height - 1);
        float fx = x - x0, fy = y - y0;
        return (source.Read(x0, y0) * (1 - fx) + source.Read(x1, y0) * fx) * (1 - fy) +
               (source.Read(x0, y1) * (1 - fx) + source.Read(x1, y1) * fx) * fy;
    }
}
