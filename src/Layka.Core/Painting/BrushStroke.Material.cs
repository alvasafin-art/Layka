using SkiaSharp;

namespace Layka.Painting;

public sealed unsafe partial class BrushStroke
{
    private readonly bool material, dynamics;
    private BrushSample previousSample;
    private uint randomState = 0xA512D983;
    private float Noise()
    {
        randomState ^= randomState << 13;
        randomState ^= randomState >> 17;
        randomState ^= randomState << 5;
        return randomState * (2f / uint.MaxValue) - 1;
    }

    // A dab's transform travels with it through tile batching. Never read live tablet state on workers.
    private SKPoint ConfigureDab(SKPoint center, BrushSample input, float t, float dx, float dy)
    {
        var pen = input;
        if (t < 1)
        {
            pen = input with
            {
                TiltX = float.Lerp(previousSample.TiltX, input.TiltX, t),
                TiltY = float.Lerp(previousSample.TiltY, input.TiltY, t),
                Twist = previousSample.Twist + t * MathF.IEEERemainder(input.Twist - previousSample.Twist, 360)
            };
        }
        if (settings.TiltSize > 0) radius *= (float)settings.TiltScale(pen);
        if (settings.SizeJitter > 0) radius = Math.Max(.5f, radius * (1 - Math.Abs(Noise()) * (float)settings.SizeJitter));
        if (settings.Orientation != BrushOrientation.Fixed || settings.RotationJitter > 0)
        {
            var direction = ToDocument.MapVector(dx, dy);
            var degrees = pen.Angle(settings, -Math.Atan2(direction.Y, direction.X) * 180 / Math.PI);
            if (settings.RotationJitter > 0) degrees += Noise() * settings.RotationJitter;
            ellipse = new EllipseTip(degrees, settings.TipRoundness, ToDocument, strokeScale);
        }
        if (settings.Scatter > 0)
        {
            var spread = 2 * radius * (float)settings.Scatter;
            center += new SKPoint(Noise() * spread, Noise() * spread);
        }
        return center;
    }

    private bool AccumulateMaterial(SKRectI rect, SKPoint center, float size, float flow, EllipseTip tip)
    {
        if (flow <= 0) return false;
        var shape = settings.Tip;
        var grain = settings.Grain;
        var extent = shape == null ? 1 : Math.Max(shape.Width, shape.Height);
        var mask = shape?.AtScale(2 * size / extent) ?? default;
        float sx = shape == null ? 0 : extent / (2 * size * shape.Width);
        float sy = shape == null ? 0 : extent / (2 * size * shape.Height);
        var scale = (float)Math.Clamp(settings.GrainScale, .05, 100);
        var texture = grain?.AtScale(scale / strokeScale) ?? default;
        float gx = grain == null ? 0 : 1 / (scale * grain.Width);
        float gy = grain == null ? 0 : 1 / (scale * grain.Height);
        var depth = (float)settings.GrainDepth;
        var transform = ToDocument;
        var fixedPaper = grain != null && !settings.MovingGrain;
        var pixelPaper = fixedPaper && selectionTranslationOnly && scale == 1 && strokeScale == 1 &&
            transform.TransX == (int)transform.TransX && transform.TransY == (int)transform.TransY &&
            (texture.Width & (texture.Width - 1)) == 0 && (texture.Height & (texture.Height - 1)) == 0;
        bool changed = false;
        for (int y = rect.Top; y < rect.Bottom; y++)
        {
            float dy = y + .5f - center.Y;
            for (int start = rect.Left; start < rect.Right;)
            {
                var end = Math.Min(rect.Right, (start | (StrokeCoverage.TileSize - 1)) + 1);
                var row = coverage.WritableRowSegment(start, y, end - start);
                for (int i = 0; i < row.Length; i++)
                {
                    var old = row[i];
                    var x = start + i;
                    if (old == ushort.MaxValue || HasMappedClip && !InsideMappedClip(x, y)) continue;
                    float dx = x + .5f - center.X;
                    tip.Project(dx, dy, out var u, out var v);
                    var amount = shape == null ? OvalCoverage(tip, dx, dy, size)
                        : mask.Sample(.5f + u * sx, .5f + v * sy, false, settings.InvertTip);
                    if (amount <= 0) continue;
                    float ceiling = ushort.MaxValue;
                    if (grain != null)
                    {
                        // Fixed paper caps coverage so repeated passes preserve the same tooth.
                        float value;
                        if (pixelPaper)
                        {
                            // On an unscaled layer the document pixel is already a texel center.
                            int tx = (x + (int)transform.TransX) & (texture.Width - 1);
                            int ty = (y + (int)transform.TransY) & (texture.Height - 1);
                            value = texture.Data[ty * texture.Width + tx] / 255f;
                            if (settings.InvertGrain) value = 1 - value;
                        }
                        else
                        {
                            var pos = !fixedPaper ? new SKPoint(u * strokeScale, v * strokeScale)
                                : selectionTranslationOnly ? new SKPoint(x + .5f + transform.TransX, y + .5f + transform.TransY)
                                : transform.MapPoint(x + .5f, y + .5f);
                            value = texture.Sample(pos.X * gx, pos.Y * gy, true, settings.InvertGrain);
                        }
                        if (settings.MovingGrain) amount *= 1 - depth * (1 - value);
                        else ceiling *= 1 - depth * (1 - value);
                    }
                    if (old >= ceiling) continue;
                    var next = (ushort)Math.Clamp((int)MathF.Round(old + (ceiling - old) * amount * flow), 0, ushort.MaxValue);
                    if (next == old) continue;
                    row[i] = next;
                    changed = true;
                }
                start = end;
            }
        }
        return changed;
    }
}
