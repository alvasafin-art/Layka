using System.Numerics;
using SkiaSharp;

namespace Layka.Rendering;

/// <summary>Separable Lanczos-3 in premultiplied working colors. Only one intermediate scanline per worker.</summary>
internal static class LanczosResampler
{
    private readonly record struct Kernel(int Start, float[] Weights);

    private static Kernel[] Kernels(int source, int target)
    {
        var ratio = (double)source / target;
        var scale = Math.Max(1, ratio);
        var result = new Kernel[target];
        for (var i = 0; i < target; i++)
        {
            if (source == target) { result[i] = new(i, [1]); continue; }
            var center = (i + 0.5) * ratio - 0.5;
            var start = Math.Max(0, (int)Math.Ceiling(center - 3 * scale));
            var end = Math.Min(source - 1, (int)Math.Floor(center + 3 * scale));
            var weights = new float[end - start + 1];
            double sum = 0;
            for (var j = 0; j < weights.Length; j++)
            {
                var x = Math.PI * (start + j - center) / scale;
                var weight = x == 0 ? 1 : 3 * Math.Sin(x) * Math.Sin(x / 3) / (x * x);
                weights[j] = (float)weight;
                sum += weight;
            }
            for (var j = 0; j < weights.Length; j++) weights[j] /= (float)sum;
            result[i] = new(start, weights);
        }
        return result;
    }

    public static unsafe void Scale(SKBitmap source, SKBitmap target)
    {
        var mask = source.ColorType == SKColorType.Alpha8;
        var input = mask ? default : new PixelBuffer(source);
        var output = mask ? default : new PixelBuffer(target);
        var src = (byte*)source.GetPixels();
        var dst = (byte*)target.GetPixels();
        int srcStride = source.RowBytes, dstStride = target.RowBytes;
        // Filter the axis with the larger reduction first, including extreme changes of aspect ratio.
        var columns = (long)target.Height * source.Width > (long)target.Width * source.Height;
        var across = columns ? source.Height : source.Width;
        var first = columns ? Kernels(source.Width, target.Width) : Kernels(source.Height, target.Height);
        var second = Kernels(across, columns ? target.Height : target.Width);
        Parallel.For(0, first.Length, () => new Vector4[across], (line, _, buffer) =>
        {
            Array.Clear(buffer);
            var kernel = first[line];
            for (var k = 0; k < kernel.Weights.Length; k++)
            {
                var pos = kernel.Start + k;
                for (var j = 0; j < across; j++)
                {
                    int x = columns ? pos : j, y = columns ? j : pos;
                    Vector4 value;
                    if (mask) value = new Vector4(0, 0, 0, src[(long)y * srcStride + x] / 255f);
                    else
                    {
                        var p = input.Read(x, y);
                        value = new Vector4(p.R, p.G, p.B, p.A);
                    }
                    buffer[j] += value * kernel.Weights[k];
                }
            }
            for (var j = 0; j < second.Length; j++)
            {
                var taps = second[j];
                var sum = Vector4.Zero;
                for (var k = 0; k < taps.Weights.Length; k++) sum += buffer[taps.Start + k] * taps.Weights[k];
                int x = columns ? line : j, y = columns ? j : line;
                if (mask) dst[(long)y * dstStride + x] = (byte)MathF.Round(255 * Math.Clamp(sum.W, 0, 1));
                else output.Write(x, y, new(sum.X, sum.Y, sum.Z, sum.W));
            }
            return buffer;
        }, _ => { });
        GC.KeepAlive(source);
        target.NotifyPixelsChanged();
    }
}
