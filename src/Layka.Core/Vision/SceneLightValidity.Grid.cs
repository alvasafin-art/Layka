using System.Numerics;
using System.Runtime.InteropServices;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Vision;

internal static partial class SceneLightValidity
{
    // Decide coverage before upsampling. Guiding depth with luminance imprints lettering
    // and fine texture on geometry, leaving a lit fringe outside the subject.
    internal static (float[] Depth, byte[] Mask) Analyze(SKBitmap image, RelativeLightDepth.Field grid,
        float[] normals, bool hasInfinity, CancellationToken cancellation)
    {
        var (w, h, far) = grid;
        using var guide = Pixels.NewColor(w, h);
        using (var canvas = new SKCanvas(guide))
            canvas.DrawImage(Pixels.ImageOf(image), SKRect.Create(w, h), new SKSamplingOptions(SKFilterMode.Linear));

        var width = image.Width;
        var height = image.Height;
        var source = MemoryMarshal.Cast<float, Vector3>(normals);
        var scaled = new float[3 * w * h];
        var vectors = MemoryMarshal.Cast<float, Vector3>(scaled.AsSpan());
        for (var y = 0; y < h; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            var py = Math.Clamp((y + .5f) * height / h - .5f, 0, height - 1);
            var top = (int)py * width;
            var bottom = Math.Min((int)py + 1, height - 1) * width;
            for (var x = 0; x < w; x++)
            {
                var px = Math.Clamp((x + .5f) * width / w - .5f, 0, width - 1);
                var left = (int)px;
                var right = Math.Min(left + 1, width - 1);
                vectors[y * w + x] = Vector3.Lerp(
                    Vector3.Lerp(source[top + left], source[top + right], px - left),
                    Vector3.Lerp(source[bottom + left], source[bottom + right], px - left), py - (int)py);
            }
        }
        var mask = Build(guide, far, scaled, hasInfinity, cancellation);
        var depth = RelativeLightDepth.Resize(grid, width, height).Values;
        if (w != width || h != height)
        {
            var weights = Array.ConvertAll(mask, v => (float)v);
            mask = new byte[depth.Length];
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                mask[y * width + x] = (byte)MathF.Round(RelativeLightDepth.Bilinear(weights, w, h,
                    (x + .5f) * w / width - .5f, (y + .5f) * h / height - .5f));
        }
        var corrected = Refine(mask, depth, normals, width, height, cancellation);
        RelativeLightDepth.EncodeDepth(depth);
        return (depth, corrected);
    }

    // Only attenuate the background side of a strong depth step. Read the unmodified
    // mask for all decisions so that a correction cannot spread along a fine edge.
    internal static byte[] Refine(byte[] mask, float[] far, float[] normals, int w, int h, CancellationToken cancellation)
    {
        var output = (byte[])mask.Clone();
        var vectors = MemoryMarshal.Cast<float, Vector3>(normals);
        for (var y = 0; y < h; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                if (mask[i] == 0) continue;
                int At(int dx, int dy) => Math.Clamp(y + dy, 0, h - 1) * w + Math.Clamp(x + dx, 0, w - 1);
                var dx = mask[At(2, 0)] - mask[At(-2, 0)];
                var dy = mask[At(0, 2)] - mask[At(0, -2)];
                var gradient = MathF.Sqrt(dx * dx + dy * dy);
                if (gradient < 32) continue;
                int Ray(int r) => At((int)MathF.Round(dx * r / gradient), (int)MathF.Round(dy * r / gradient));
                var back = Ray(-3);
                var front = Ray(3);
                if (mask[back] > 32 || mask[front] < 220) continue;
                var edge = Smooth(.045f, .20f, far[back] - far[front]);
                var outer = Ray(-5);
                if (edge == 0 || vectors[back].LengthSquared() < .12f || vectors[front].LengthSquared() < .12f ||
                    vectors[outer].LengthSquared() < .12f || vectors[i].LengthSquared() < .12f) continue;
                var bg = Vector3.Normalize(vectors[back]);
                var angle = Vector3.Distance(Vector3.Normalize(vectors[front]), bg);
                if (angle <= .26f) continue;
                var distance = Vector3.Distance(Vector3.Normalize(vectors[i]), bg);
                var match = 1 - Smooth(.17f, .68f, distance / angle);
                var stable = 1 - Smooth(.12f, .42f, Vector3.Distance(bg, Vector3.Normalize(vectors[outer])));
                var cut = edge * Smooth(.26f, .65f, angle) * match * stable * Smooth(32, 160, gradient);
                for (var step = 0; step <= 2 && cut > 0; step++)
                {
                    var j = Ray(-step);
                    if (mask[j] > mask[i] || far[j] + .03f < far[i] || vectors[j].LengthSquared() < .12f) break;
                    var attenuation = step == 0 ? cut :
                        cut * (1 - Smooth(.22f, .55f, Vector3.Distance(bg, Vector3.Normalize(vectors[j]))));
                    output[j] = Math.Min(output[j], (byte)MathF.Round(mask[j] * (1 - attenuation)));
                }
            }
        }
        return output;
    }
}
