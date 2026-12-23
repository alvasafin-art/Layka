using Layka.Rendering;
using SkiaSharp;

namespace Layka.Painting;

public sealed unsafe partial class BrushStroke
{
    private readonly bool mixing;
    private PixelValue pigment;
    private SKPoint? lastWet;
    private float load = 1;

    // The reservoir follows the gesture in order. Only the rows of one deposit may run in parallel.
    private bool PaintWet(SKPoint center, SKRectI area, float flow)
    {
        if (flow <= 0) return false;
        var step = lastWet is { } prev ? (center - prev).Length / (2 * fullRadius) : 0;
        if (lastWet == null)
            pigment = new(premulColor[0] / 255, premulColor[1] / 255, premulColor[2] / 255, premulColor[3] / 255);
        lastWet = center;
        if (settings.Depletion > 0) load *= MathF.Exp(-step * (float)settings.Depletion * .5f);
        if (settings.Pickup > 0)
        {
            var pixels = new PixelBuffer(Working);
            var basePixels = new PixelBuffer(original);
            PixelValue sum = default;
            float total = 0;
            // Bounded sampling cost even for very large brushes. Weight the contact patch by
            // selection and alpha so empty pixels cannot introduce black into the reservoir.
            int stride = Math.Max(1, (int)(radius / 4));
            for (int y = area.Top + Math.Min(area.Height - 1, stride / 2); y < area.Bottom; y += stride)
            for (int x = area.Left + Math.Min(area.Width - 1, stride / 2); x < area.Right; x += stride)
            {
                if (HasMappedClip && !InsideMappedClip(x, y)) continue;
                var weight = 1 - ellipse!.Value.Distance(x + .5f - center.X, y + .5f - center.Y) / radius;
                if (weight <= 0) continue;
                weight *= SelectionAt(x, y);
                // Sample some untouched color under the deposit as well. Dense spacing
                // otherwise samples only paint laid down by the previous dab.
                var layer = basePixels.Read(x, y);
                var wet = pixels.Read(x, y);
                sum += (layer * .65f + wet * .35f) * weight;
                total += weight;
            }
            if (sum.A > 0)
            {
                var pickup = (float)settings.Pickup;
                var fraction = (1 - MathF.Pow(1 - pickup, step == 0 ? 1 : step * 2)) * Math.Min(1, sum.A / total);
                pigment = pigment * (1 - fraction) + WithAlpha(sum, pigment.A) * fraction;
            }
        }
        return AccumulateCoverage(area, center, flow * load * (1 - (float)settings.Dilution));
    }

    private bool Deposit(PixelBuffer source, PixelBuffer output, int x, int y, float flow, float ceiling)
    {
        // Interpolate towards the stroke's opacity limit relative to the untouched layer.
        // Passing over the same pixel can change the hue without exceeding that limit.
        var cap = (float)settings.Opacity * SelectionAt(x, y) * ceiling;
        if (cap <= 0) return false;
        var target = pigment;
        var alpha = 1f;
        if (cap != 1 || LockTransparency)
        {
            var before = source.Read(x, y);
            alpha = before.A;
            if (LockTransparency && alpha <= 0) return false;
            target = before * (1 - cap) + pigment * cap;
        }
        var current = output.Read(x, y);
        var value = current + (target - current) * flow;
        output.Write(x, y, LockTransparency ? WithAlpha(value, alpha) : value);
        return true;
    }
}
