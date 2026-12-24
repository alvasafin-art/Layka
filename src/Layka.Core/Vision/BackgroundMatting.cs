using System.Numerics;
using Layka.Rendering;
using Layka.Selections;
using SkiaSharp;

namespace Layka.Vision;

internal static class BackgroundMatting
{
    internal static void RequireModels()
    {
        if (!LocalSelectionModels.Background.All(ModelRunner.CanRun))
            throw new InvalidOperationException("Install BiRefNet V1 Lite Matting and ViTMatte Small D646 in AI Settings → Models.");
    }

    internal static SKBitmap Refine(SKBitmap source, SKBitmap grid, CancellationToken token, bool wider = false)
    {
        using var prior = Upsample(source, grid, token);
        int side = Math.Max(source.Width, source.Height);
        int radius = side > 1024 ? (int)Math.Round(side / 200d) : 8;
        using var band = VitMatte.Trimap(prior, wider ? 2 * radius : radius, token);
        using var detail = VitMatte.Predict(source, band, selection: false, token);
        using var display = Pixels.IsSrgb8(source) ? null : Pixels.DisplayCopy(source);
        return Combine(display ?? source, prior, detail, token);
    }

    private static SKBitmap Upsample(SKBitmap source, SKBitmap grid, CancellationToken token)
    {
        if (source.Width <= grid.Width && source.Height <= grid.Height)
            return LocalSelectionGeometry.ScaleForeground(grid, source);

        using var scaled = LocalSelectionGeometry.ScaleForeground(grid, source);
        using var display = Pixels.IsSrgb8(source) ? null : Pixels.DisplayCopy(source);
        var guide = display ?? source;
        using var small = Pixels.NewColor(grid.Width, grid.Height);
        using (var canvas = new SKCanvas(small))
            canvas.DrawImage(Pixels.ImageOf(guide), SKRect.Create(grid.Width, grid.Height), new SKSamplingOptions(SKFilterMode.Linear));
        using var trimap = AlphaMatting.Trimap(scaled, 2);
        return RgbGuidedMatting.Upsample(guide, small, grid, trimap, token);
    }

    // Fit a two-colour mixture in a reflected 13x13 window. The rolling sums use
    // only a row of moments. Texture, weak contrast and poor fits reduce trust.
    private struct Region
    {
        public float Weight, Energy;
        public Vector3 Sum;
        public readonly Vector3 Mean => Sum / Math.Max(Weight, .000169f);
        public readonly float Variance => Math.Max(0, Energy / Math.Max(Weight, .000169f) - Mean.LengthSquared());

        public void Add(Vector3 rgb, float alpha, int sign)
        {
            float t = Math.Clamp((alpha - .83f) / .17f, 0, 1);
            float weight = t * t * sign;
            Weight += weight;
            Sum += weight * rgb;
            Energy += weight * rgb.LengthSquared();
        }

        public void Merge(Region r, int sign)
        {
            Weight += sign * r.Weight;
            Sum += sign * r.Sum;
            Energy += sign * r.Energy;
        }
    }

    private static int Reflect(int i, int size)
    {
        i = (i % (size * 2) + size * 2) % (size * 2);
        return i < size ? i : size * 2 - 1 - i;
    }

    internal static SKBitmap Combine(SKBitmap image, SKBitmap prior, SKBitmap detail, CancellationToken token)
    {
        int w = image.Width, h = image.Height;
        var rgb = new PixelBuffer(image);
        var front = new Region[w];
        var back = new Region[w];
        float Blend(int x, int y)
        {
            float p = prior.GetPixelSpan()[y * prior.RowBytes + x] / 255f;
            float delta = detail.GetPixelSpan()[y * detail.RowBytes + x] / 255f - p;
            float agree = 1 - Math.Clamp((Math.Abs(delta) - .3f) / .65f, 0, 1);
            return p + (.35f + .4f * agree) * delta;
        }

        Vector3 Color(int x, int y)
        {
            var c = rgb.Read(x, y).Straight;
            return new(c.R, c.G, c.B);
        }

        void Accumulate(int row, int sign)
        {
            int y = Reflect(row, h);
            for (int x = 0; x < w; x++)
            {
                var c = Color(x, y);
                float alpha = Blend(x, y);
                front[x].Add(c, alpha, sign);
                back[x].Add(c, 1 - alpha, sign);
            }
        }

        var result = Pixels.NewMask(w, h);
        try
        {
            var output = result.GetPixelSpan();
            for (int j = -6; j < 6; j++) Accumulate(j, 1);
            for (int y = 0; y < h; y++)
            {
                token.ThrowIfCancellationRequested();
                Accumulate(y + 6, 1);
                Region f = default, b = default;
                for (int j = -6; j < 6; j++)
                {
                    f.Merge(front[Reflect(j, w)], 1);
                    b.Merge(back[Reflect(j, w)], 1);
                }
                for (int x = 0; x < w; x++)
                {
                    f.Merge(front[Reflect(x + 6, w)], 1);
                    b.Merge(back[Reflect(x + 6, w)], 1);
                    float a = Blend(x, y);
                    if (a > 0 && a < 1 && f.Weight > .000169f && b.Weight > .000169f)
                    {
                        var axis = f.Mean - b.Mean;
                        var relative = Color(x, y) - b.Mean;
                        float gap = axis.LengthSquared();
                        float mix = Math.Clamp(Vector3.Dot(relative, axis) / (gap + 1e-6f), 0, 1);
                        float error = (relative - mix * axis).LengthSquared();
                        float trust = Math.Min(1, Math.Min(f.Weight, b.Weight) * (20f / 169)) *
                            gap / (gap + 4 * (f.Variance + b.Variance) + .016f) * MathF.Exp(-error / .009f);
                        a += .8f * trust * Math.Clamp((.72f - Math.Abs(mix - a)) / .45f, 0, 1) * (mix - a);
                    }
                    output[y * result.RowBytes + x] = (byte)MathF.Round(255 * a);
                    f.Merge(front[Reflect(x - 6, w)], -1);
                    b.Merge(back[Reflect(x - 6, w)], -1);
                }
                Accumulate(y - 6, -1);
            }
            Pixels.Invalidate(result);
            return result;
        }
        catch { result.Dispose(); throw; }
    }
}
