using System.Numerics;
using Layka.Editing;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Vision;

// Multilevel foreground estimation (Germer et al.). Solve the compositing
// equation with four-neighbour colour smoothness, coarse to fine.
internal static class CutoutColors
{
    private readonly record struct Pair(Vector3 Front, Vector3 Back);

    internal static SKBitmap Apply(SKBitmap source, SKBitmap matte, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var cutout = EditorSession.ApplyForegroundAlpha(source, matte);
        try
        {
            var input = new PixelBuffer(source);
            var output = new PixelBuffer(cutout);
            var mask = matte.GetPixelSpan();
            // Limit peak memory on large photos and skip fully hard tiles.
            const int tile = 1536, halo = 96;
            for (int top = 0; top < source.Height; top += tile)
                for (int left = 0; left < source.Width; left += tile)
                {
                    token.ThrowIfCancellationRequested();
                    int right = Math.Min(source.Width, left + tile), bottom = Math.Min(source.Height, top + tile);
                    int x0 = Math.Max(0, left - halo), y0 = Math.Max(0, top - halo);
                    int w = Math.Min(source.Width, right + halo) - x0, h = Math.Min(source.Height, bottom + halo) - y0;
                    Pair[]? colors = null;
                    for (int y = top; y < bottom; y++)
                        for (int x = left; x < right; x++)
                        {
                            byte a = mask[y * matte.RowBytes + x];
                            if (a <= 12 || a >= 243 || input.Read(x, y).A < .999f) continue;
                            colors ??= Estimate(input, matte, x0, y0, w, h, token);
                            var c = colors[(y - y0) * w + x - x0].Front;
                            output.Write(x, y, new PixelValue(c.X, c.Y, c.Z, output.Read(x, y).A).Premultiplied);
                        }
                }
            Pixels.Invalidate(cutout);
            return cutout;
        }
        catch { cutout.Dispose(); throw; }
    }

    private static Pair[] Estimate(PixelBuffer image, SKBitmap matte, int left, int top, int width, int height,
        CancellationToken token)
    {
        var mask = matte.GetPixelSpan();
        Vector3 Read(int x, int y)
        {
            var c = image.Read(x + left, y + top).Straight;
            return new(c.R, c.G, c.B);
        }

        Vector3 front = default, back = default;
        int fg = 0, bg = 0;
        for (int y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                byte a = mask[(top + y) * matte.RowBytes + left + x];
                if (a > 229) { front += Read(x, y); fg++; }
                if (a < 26) { back += Read(x, y); bg++; }
            }
        }
        Pair[] previous = [new(front / Math.Max(1, fg), back / Math.Max(1, bg))];
        int pw = 1, ph = 1, levels = Math.Max(1, (int)Math.Ceiling(Math.Log2(Math.Max(width, height))));
        for (int level = 0; level <= levels; level++)
        {
            int w = (int)Math.Round(Math.Pow(width, (double)level / levels));
            int h = (int)Math.Round(Math.Pow(height, (double)level / levels));
            var colors = new Pair[w * h];
            var alpha = new float[w * h];
            for (int y = 0; y < h; y++)
            {
                token.ThrowIfCancellationRequested();
                int row = (top + y * height / h) * matte.RowBytes + left;
                for (int x = 0; x < w; x++)
                {
                    colors[y * w + x] = previous[y * ph / h * pw + x * pw / w];
                    alpha[y * w + x] = mask[row + x * width / w] / 255f;
                }
            }
            int passes = Math.Max(w, h) <= 32 ? 10 : 2;
            for (int pass = 0; pass < passes; pass++)
                for (int y = 0; y < h; y++)
                {
                    token.ThrowIfCancellationRequested();
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        float a = alpha[i], b = 1 - a, smooth = 0;
                        var rgb = Read(x * width / w, y * height / h);
                        var f = rgb * a;
                        var g = rgb * b;
                        void Add(int j)
                        {
                            float weight = 1e-5f + Math.Abs(a - alpha[j]);
                            smooth += weight;
                            f += weight * colors[j].Front;
                            g += weight * colors[j].Back;
                        }
                        Add(x > 0 ? i - 1 : i);
                        Add(x + 1 < w ? i + 1 : i);
                        Add(y > 0 ? i - w : i);
                        Add(y + 1 < h ? i + w : i);
                        float det = smooth * (smooth + a * a + b * b);
                        colors[i] = new(
                            Vector3.Clamp(((b * b + smooth) * f - (a * b) * g) / det, Vector3.Zero, Vector3.One),
                            Vector3.Clamp(((a * a + smooth) * g - (a * b) * f) / det, Vector3.Zero, Vector3.One));
                    }
                }
            previous = colors;
            pw = w;
            ph = h;
        }
        return previous;
    }
}
