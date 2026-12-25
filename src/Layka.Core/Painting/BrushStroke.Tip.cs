using Layka.Rendering;
using SkiaSharp;

namespace Layka.Painting;

public sealed unsafe partial class BrushStroke
{
    /// <summary>A single dab at full pressure. Fits the brush to the sample if necessary.</summary>
    public static SKBitmap RenderTip(BrushSettings settings, int side, SKColor? ink = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(side, 5);
        using var blank = Pixels.NewColor(side, side);
        var extent = settings.Tip == null ? RadialProfile.SupportRadius(settings.Hardness) : 1;
        using var sample = new BrushStroke(blank, settings with { Size = Math.Clamp(settings.Size, 1, Math.Min(side - 4, (side - 2) / extent)) },
            BrushMode.Paint, ink ?? SKColors.White);
        var center = new SKPoint(side / 2f, side / 2f);
        if (sample.profile != null || sample.material || sample.dynamics)
        {
            sample.AddPoint(center);
            return sample.Working;
        }
        var area = sample.StampBounds(center);
        // A preview uses the actual coverage and opacity without waking up the GPU.
        if (sample.AccumulateCoverage(area, center, sample.DabFlow())) sample.RecomputeBand(area);
        return sample.Working;
    }

    // Converts target pixels to brush coordinates, where a rotated oval is a circle.
    // An affine layer/mask transform is included so the angle is relative to the canvas.
    private readonly struct EllipseTip
    {
        private readonly float xx, xy, yx, yy;
        public readonly float ExtentX, ExtentY, MaxSlope, BoxX, BoxY;

        public EllipseTip(BrushSettings settings, SKMatrix toDocument, float scale)
            : this(settings.TipAngle, settings.TipRoundness, toDocument, scale) { }

        public EllipseTip(double degrees, double roundness, SKMatrix toDocument, float scale)
        {
            var angle = (float)(degrees * Math.PI / 180);
            var (sin, cos) = MathF.SinCos(angle);
            var minorScale = scale * (float)roundness;
            xx = (cos * toDocument.ScaleX - sin * toDocument.SkewY) / scale;
            xy = (cos * toDocument.SkewX - sin * toDocument.ScaleY) / scale;
            yx = (sin * toDocument.ScaleX + cos * toDocument.SkewY) / minorScale;
            yy = (sin * toDocument.SkewX + cos * toDocument.ScaleY) / minorScale;
            var determinant = MathF.Abs(xx * yy - xy * yx);
            ExtentX = MathF.Sqrt(yy * yy + xy * xy) / determinant;
            ExtentY = MathF.Sqrt(yx * yx + xx * xx) / determinant;
            BoxX = (MathF.Abs(yy) + MathF.Abs(xy)) / determinant;
            BoxY = (MathF.Abs(yx) + MathF.Abs(xx)) / determinant;
            MaxSlope = MathF.Sqrt(xx * xx + xy * xy + yx * yx + yy * yy);
        }

        public void Project(float dx, float dy, out float u, out float v)
        {
            u = xx * dx + xy * dy;
            v = yx * dx + yy * dy;
        }

        public float Distance(float dx, float dy)
        {
            Project(dx, dy, out var u, out var v);
            return MathF.Sqrt(u * u + v * v);
        }

        public float Slope(float u, float v, float distance)
        {
            if (distance < 1e-6f) return MaxSlope;
            float x = xx * u + yx * v, y = xy * u + yy * v;
            return MathF.Sqrt(x * x + y * y) / distance;
        }
    }

    private float OvalCoverage(EllipseTip tip, float dx, float dy, float radius)
    {
        tip.Project(dx, dy, out var u, out var v);
        return ProjectedOvalCoverage(tip, u, v, radius);
    }

    // The projected mask is identical for a moving nib, an isolated stamp
    // and a procedural base under a grain or a secondary mask.
    private float ProjectedOvalCoverage(EllipseTip? tip, float u, float v, float size)
    {
        var d2 = u * u + v * v;
        if (hardness >= .995f || size * (1 - hardness) < 1)
        {
            var distance = MathF.Sqrt(d2);
            var slope = tip?.Slope(u, v, distance) ?? 1;
            return Math.Clamp((size - distance) / Math.Max(slope, 1e-6f) + .5f, 0, 1);
        }
        if (size * settings.TipRoundness > 2) return profile!.At(d2 / (size * size));
        var width = tip?.MaxSlope ?? 1;
        var lo = MathF.Sqrt(d2) - .5f * width;
        var sum = 0f;
        for (var j = 0; j < 8; j++)
        {
            var pos = (lo + (j + .5f) * width / 8) / size;
            sum += profile!.At(pos * pos);
        }
        return sum / 8;
    }
}
