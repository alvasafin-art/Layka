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
        var extent = settings.Sweeps ? RadialProfile.SupportRadius(settings.Hardness) : 1;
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

    private float ProjectedOvalCoverage(EllipseTip tip, float u, float v, float radius)
    {
        var squared = u * u + v * v;
        var outer = radius + .75f * tip.MaxSlope;
        if (squared >= outer * outer) return 0;
        var inner = radius - .75f * tip.MaxSlope;
        if (inner > 0 && squared <= inner * inner)
            return hardness >= .995f ? 1 : SoftCoverage(squared, radius);

        var distance = MathF.Sqrt(squared);
        var slope = tip.Slope(u, v, distance);
        // Integrate the profile across a pixel in the local normal direction.
        // With center sampling alone, narrow soft dabs can miss every pixel.
        var start = distance - .5f * slope;
        var end = distance + .5f * slope;
        if (hardness >= .995f) return Math.Clamp((MathF.Min(end, radius) - MathF.Max(start, -radius)) / slope, 0, 1);
        return Math.Clamp((IntegratedSoftCoverage(end, radius) - IntegratedSoftCoverage(start, radius)) / slope, 0, 1);
    }

    private float IntegratedSoftCoverage(float distance, float radius)
    {
        var inner = radius * hardness;
        var length = MathF.Min(MathF.Abs(distance), radius);
        if (length <= inner) return MathF.CopySign(length, distance);
        var fade = MathF.Max(1e-6f, radius - inner);
        var t = Math.Clamp((length - inner) / fade, 0, 1);
        // Integral of SoftProfile over the fade: the same normalised truncated
        // Gaussian sampled by the radial table, so oval antialiasing matches it.
        var area = inner + fade * SoftProfileIntegral(t);
        return MathF.CopySign(area, distance);
    }

    private static float SoftProfileIntegral(float t)
    {
        if (t <= 0) return 0;
        if (t >= 1) t = 1;
        var scale = .5f * MathF.Sqrt(MathF.PI / SoftProfileK) / SoftNorm;
        var tail = SoftEdge / SoftNorm;
        return scale * ErrorFunction(MathF.Sqrt(SoftProfileK) * t) - tail * t;
    }

    // Abramowitz and Stegun 7.1.26, |error| < 1.5e-7.
    private static float ErrorFunction(float x)
    {
        var sign = MathF.Sign(x);
        x = MathF.Abs(x);
        var t = 1f / (1f + .3275911f * x);
        var poly = ((((1.061405429f * t - 1.453152027f) * t + 1.421413741f) * t - .284496736f) * t + .254829592f) * t;
        return sign * (1 - poly * MathF.Exp(-x * x));
    }
}
