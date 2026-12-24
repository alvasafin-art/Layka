using Layka.Rendering;
using SkiaSharp;

namespace Layka.Vision;

internal static class VitMatte
{
    private static readonly SemaphoreSlim gate = new(1, 1);

    // Five-pixel L2 chamfer stencil. A single field measures distance to
    // the opposite class on both sides of the 0.5 contour.
    internal static SKBitmap Trimap(SKBitmap prior, int radius, CancellationToken token)
    {
        int w = prior.Width, h = prior.Height;
        var distance = new float[checked(w * h)];
        int inside = 0;
        Pass(1);
        Pass(-1);
        var input = prior.GetPixelSpan();
        double inner = radius;
        while (inner > 1 && inside > 0)
        {
            int remaining = 0;
            for (int y = 0; y < h; y++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = 0; x < w; x++)
                    if (input[y * prior.RowBytes + x] >= 128 && distance[y * w + x] > inner) remaining++;
            }
            if (remaining >= inside * .35) break;
            inner *= .65;
        }
        var result = Pixels.NewMask(w, h);
        try
        {
            var output = result.GetPixelSpan();
            for (int y = 0; y < h; y++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = 0; x < w; x++)
                {
                    byte a = input[y * prior.RowBytes + x];
                    float d = distance[y * w + x];
                    output[y * result.RowBytes + x] = a >= 245 && d > inner ? (byte)255 :
                        a <= 10 && d > radius ? (byte)0 : (byte)128;
                }
            }
            return result;
        }
        catch { result.Dispose(); throw; }

        void Pass(int step)
        {
            var pixels = prior.GetPixelSpan();
            for (int y = step > 0 ? 0 : h - 1; (uint)y < h; y += step)
            {
                token.ThrowIfCancellationRequested();
                for (int x = step > 0 ? 0 : w - 1; (uint)x < w; x += step)
                {
                    bool fg = pixels[y * prior.RowBytes + x] >= 128;
                    if (step > 0 && fg) inside++;
                    float d = step > 0 ? radius + 1 : distance[y * w + x];
                    foreach (var (dx, dy, cost) in stencil)
                    {
                        int nx = x + step * dx, ny = y + step * dy;
                        if ((uint)nx >= w || (uint)ny >= h) continue;
                        float previous = (pixels[ny * prior.RowBytes + nx] >= 128) == fg ? distance[ny * w + nx] : 0;
                        d = Math.Min(d, previous + cost);
                    }
                    distance[y * w + x] = d;
                }
            }
        }
    }

    private static readonly (int X, int Y, float Cost)[] stencil =
    [
        (-1, 0, 1), (0, -1, 1), (-1, -1, 1.4f), (1, -1, 1.4f),
        (-2, -1, 2.1969f), (2, -1, 2.1969f), (-1, -2, 2.1969f), (1, -2, 2.1969f)
    ];

    internal static SKBitmap Predict(SKBitmap source, SKBitmap trimap, bool selection, CancellationToken token)
    {
        gate.Wait(token);
        try
        {
            using var display = Pixels.IsSrgb8(source) ? null : Pixels.DisplayCopy(source);
            return Solve(display ?? source, trimap, selection, token);
        }
        finally { gate.Release(); }
    }

    // Native scale, with a 112 px context halo and an 80 px crossfade.
    // Accumulate one row of tiles at a time, even on tall documents.
    private const int Tile = 768, Halo = 112, Step = Tile - Halo * 2;

    private static IEnumerable<int> Starts(int size, int span)
    {
        for (int p = 0; ; p += Step)
        {
            int origin = Math.Clamp(p - Halo, 0, size - span);
            yield return origin;
            if (origin + span == size) yield break;
        }
    }

    private static float Weight(int i, int span, int start, int size)
    {
        int edge = Math.Min(start == 0 ? span : i, start + span == size ? span : span - 1 - i);
        return span == size ? 1 : Math.Clamp((edge - Halo + 41) / 80f, 0, 1);
    }

    private static SKBitmap Solve(SKBitmap image, SKBitmap trimap, bool selection, CancellationToken token)
    {
        int w = image.Width, h = image.Height;
        bool tiled = Math.Max(w, h) > 1024;
        int tw = tiled ? Math.Min(w, Tile) : w, th = tiled ? Math.Min(h, Tile) : h;
        var result = Pixels.Clone(trimap);
        try
        {
            var alpha = result.GetPixelSpan();
            var sum = new float[checked(w * th)];
            var count = new float[sum.Length];
            var starts = Starts(h, th).ToArray();
            for (int row = 0; row < starts.Length; row++)
            {
                int top = starts[row];
                foreach (int left in Starts(w, tw))
                {
                    token.ThrowIfCancellationRequested();
                    if (!HasUnknown(trimap, left, top, tw, th)) continue;
                    var detail = Infer(image, trimap, left, top, tw, th, selection, token);
                    for (int y = 0; y < th; y++)
                    {
                        float wy = Weight(y, th, top, h);
                        if (wy == 0) continue;
                        for (int x = 0; x < tw; x++)
                        {
                            if (alpha[(top + y) * result.RowBytes + left + x] != 128) continue;
                            float weight = wy * Weight(x, tw, left, w);
                            int pos = (top + y) % th * w + left + x;
                            sum[pos] += weight * detail[y * Pad(tw) + x];
                            count[pos] += weight;
                        }
                    }
                }
                int end = row + 1 == starts.Length ? h : starts[row + 1];
                for (int y = top; y < end; y++)
                {
                    token.ThrowIfCancellationRequested();
                    for (int x = 0; x < w; x++)
                    {
                        int pos = y % th * w + x;
                        if (count[pos] == 0) continue;
                        alpha[y * result.RowBytes + x] = (byte)Math.Clamp(MathF.Round(255 * sum[pos] / count[pos]), 0, 255);
                        sum[pos] = count[pos] = 0;
                    }
                }
            }
            Pixels.Invalidate(result);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    private static bool HasUnknown(SKBitmap trimap, int x, int y, int w, int h)
    {
        var a = trimap.GetPixelSpan();
        for (int row = y; row < y + h; row++)
            if (a.Slice(row * trimap.RowBytes + x, w).Contains((byte)128)) return true;
        return false;
    }

    private static int Pad(int n) => (n + 31) & ~31;

    private static float[] Infer(SKBitmap image, SKBitmap trimap, int left, int top, int w, int h,
        bool selection, CancellationToken token)
    {
        int width = Pad(w), height = Pad(h), plane = width * height;
        var input = new float[4 * plane];
        var rgb = new PixelBuffer(image);
        var marks = trimap.GetPixelSpan();
        for (int y = 0; y < h; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = 0; x < w; x++)
            {
                int i = y * width + x;
                var p = rgb.Read(left + x, top + y).Straight;
                // These are the two input conventions evaluated for this particular export.
                input[i] = selection ? 2 * p.R - 1 : (p.R - .485f) / .229f;
                input[i + plane] = selection ? 2 * p.G - 1 : (p.G - .456f) / .224f;
                input[i + 2 * plane] = selection ? 2 * p.B - 1 : (p.B - .406f) / .225f;
                input[i + 3 * plane] = marks[(top + y) * trimap.RowBytes + left + x] / 255f;
            }
        }
        var (output, ow, oh) = ModelRunner.RunImage(LocalSelectionModels.Detail, input, width, height,
            token, LocalSelectionRuntime.PreferNativeGpu);
        if (ow != width || oh != height || output.Length != plane || output.Any(v => !float.IsFinite(v)))
            throw new InvalidDataException("Invalid ViTMatte alpha grid.");
        return output;
    }
}
