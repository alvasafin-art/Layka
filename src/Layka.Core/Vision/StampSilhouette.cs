using System.Numerics;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Vision;

/// <summary>Use the photograph to locate a boundary the depth chart has already detected.</summary>
internal sealed class StampSilhouette(SKBitmap photo, MoGeMap map, StampGeometry field)
{
    private readonly PixelBuffer pixels = new(photo);

    private struct Side
    {
        public Vector3 Color, Normal;
        public float ColorEnergy, InverseDepth;
        public int Count, ValidDepth;
    }

    public float Coverage(Vector2 point, StampChartCut cell, float raw)
    {
        if (raw is <= .001f or >= .999f) return raw;
        Span<Side> sides = stackalloc Side[2];
        sides.Clear();
        for (int corner = 0; corner < 4; corner++)
        {
            int x = (corner & 1) == 0 ? cell.Left : cell.Right;
            int y = (corner & 2) == 0 ? cell.Top : cell.Bottom;
            var position = new Vector2((x + .5f) / (field.Height * field.Aspect), (y + .5f) / field.Height);
            var color = Color(position);
            ref var side = ref sides[(cell.Reached >> corner) & 1];
            side.Color += color;
            side.ColorEnergy += color.LengthSquared();
            side.Count++;
            // Keep the raw depth decision independent of photographic texture.
            int mx = Math.Min(map.Width - 1, (int)(position.X * map.Width));
            int my = Math.Min(map.Height - 1, (int)(position.Y * map.Height));
            float depth = map.Depth[my * map.Width + mx];
            if (depth <= 0 || !float.IsFinite(depth)) continue;
            side.ValidDepth++;
            side.InverseDepth += 1 / depth;
            side.Normal += field.Normals[y * field.Width + x];
        }

        var outside = sides[0];
        var inside = sides[1];
        if (outside.Count == 0 || inside.Count == 0) return raw;
        float geometry = GeometryConfidence(outside, inside);
        if (geometry <= .01f) return raw;
        var backdrop = outside.Color / outside.Count;
        var receiver = inside.Color / inside.Count;
        var across = receiver - backdrop;
        float separation = across.LengthSquared();
        if (separation < .0036f) return raw;
        float variance = Math.Max(0, outside.ColorEnergy / outside.Count - backdrop.LengthSquared()) +
            Math.Max(0, inside.ColorEnergy / inside.Count - receiver.LengthSquared());
        var observed = Color(new(point.X / field.Aspect, point.Y)) - backdrop;
        float receiverShare = Vector3.Dot(observed, across) / separation;
        float residual = (observed - Math.Clamp(receiverShare, 0, 1) * across).Length();
        float contrast = MathF.Sqrt(separation);
        // Texture or mixed colors on either side are weak evidence. Fall back to
        // chart coverage rather than letting a printed pattern cut the mockup.
        float confidence = geometry * Smooth(.065f, .20f, contrast) *
            (1 - Smooth(.12f, .65f, variance / separation)) *
            (1 - Smooth(.22f, .72f, residual / contrast));
        float photoCoverage = Smooth(.31f, .69f, receiverShare);
        return raw + (photoCoverage - raw) * confidence;
    }

    private static float GeometryConfidence(Side outside, Side inside)
    {
        if (outside.ValidDepth == 0 || inside.ValidDepth == 0)
            return outside.ValidDepth + inside.ValidDepth > 0 ? .7f : 0;
        float a = outside.InverseDepth / outside.ValidDepth;
        float b = inside.InverseDepth / inside.ValidDepth;
        float depthBreak = Math.Abs(a - b) / Math.Max(1e-5f, Math.Max(a, b));
        float normalBreak = 0;
        if (Math.Min(outside.Normal.LengthSquared(), inside.Normal.LengthSquared()) > .1225f)
            normalBreak = 1 - Vector3.Dot(Vector3.Normalize(outside.Normal), Vector3.Normalize(inside.Normal));
        return Math.Max(Smooth(.025f, .105f, depthBreak), .7f * Smooth(.11f, .54f, normalBreak));
    }

    private Vector3 Color(Vector2 p)
    {
        float x = Math.Clamp(p.X * pixels.Width - .5f, 0, pixels.Width - 1);
        float y = Math.Clamp(p.Y * pixels.Height - .5f, 0, pixels.Height - 1);
        int x0 = (int)x, y0 = (int)y;
        int x1 = Math.Min(x0 + 1, pixels.Width - 1), y1 = Math.Min(y0 + 1, pixels.Height - 1);
        return Vector3.Lerp(
            Vector3.Lerp(RgbGuidedDepth.Rgb(pixels.Read(x0, y0)), RgbGuidedDepth.Rgb(pixels.Read(x1, y0)), x - x0),
            Vector3.Lerp(RgbGuidedDepth.Rgb(pixels.Read(x0, y1)), RgbGuidedDepth.Rgb(pixels.Read(x1, y1)), x - x0), y - y0);
    }

    private static float Smooth(float low, float high, float value)
    {
        var t = Math.Clamp((value - low) / (high - low), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
