using System.Numerics;
using System.Runtime.CompilerServices;
using Layka.ColorManagement;
using Layka.Model;
using Layka.Vision;
using SkiaSharp;

namespace Layka.Rendering;

internal static partial class RelativeDepthRenderer
{
    private static readonly ConditionalWeakTable<MoGeMap, Lazy<RelativeFogEdges>> FogEdges = new();
    private static readonly ConditionalWeakTable<SceneDepthControls, FogCurve> FogCurves = new();

    private sealed class FogCurve
    {
        private const int Levels = 4096;
        private readonly float[] opacity = new float[Levels + 1];
        private readonly float start, span;

        public FogCurve(SceneDepthControls settings)
        {
            start = (float)settings.FogStart;
            span = Math.Max(1e-3f, 1 - start);
            for (var i = 0; i <= Levels; i++)
            {
                var distance = i / (float)Levels;
                opacity[i] = 1 - MathF.Exp(-(float)settings.Density * MathF.Pow(distance, (float)settings.FogFalloff));
            }
        }

        public float At(float depth)
        {
            var p = Math.Clamp((depth - start) / span, 0, 1) * Levels;
            var i = Math.Min((int)p, Levels - 1);
            return opacity[i] + (opacity[i + 1] - opacity[i]) * (p - i);
        }
    }

    private readonly record struct FogSample(float Opacity, float Desaturation, Vector3 Reference, Vector3 Removed)
    {
        public FogSample Add(FogSample other) => new(Opacity + other.Opacity, Desaturation + other.Desaturation,
            Reference + other.Reference, Removed + other.Removed);

        public FogSample Scale(float weight) => new(Opacity * weight, Desaturation * weight, Reference * weight, Removed * weight);
    }

    private static void ApplyFog(SceneDepthEffect effect, SKBitmap backdrop, SKBitmap output,
        double x0, double y0, double step, bool parallel)
    {
        var settings = effect.Controls;
        if ((settings.Density <= 0 || settings.FogStart >= 1) && effect.Brush == null) return;
        var map = effect.Map;
        var edges = FogEdges.GetValue(map, m => new(() => new RelativeFogEdges(m))).Value;
        var curve = FogCurves.GetValue(settings, s => new(s));
        var sampler = effect.Sampler();
        var input = new PixelBuffer(backdrop);
        var destination = new PixelBuffer(output);
        var profile = Pixels.ProfileOf(backdrop);
        var fromSrgb = profile.Equals(RgbProfile.Srgb) ? null : new EncodedRgbTransform(RgbProfile.Srgb, profile);
        var toSrgb = fromSrgb == null ? null : new EncodedRgbTransform(profile, RgbProfile.Srgb);
        var tint = settings.AutoFogColor && settings.SampledAirColor == null ? AirByMap.GetValue(map, m => EstimateAir(m, null)).Color :
            Rgb(settings.AutoFogColor ? settings.SampledAirColor!.Value : settings.FogColor);
        if (fromSrgb != null) tint = fromSrgb.Map(tint);
        var desaturation = (float)settings.FogDesaturation;
        var smoothing = (float)settings.EdgeSmoothing;
        var samples = step <= 1 ? 1 : step <= 4 ? 2 : 4;

        if (parallel) Parallel.For(0, input.Height, PaintRow);
        else for (var y = 0; y < input.Height; y++) PaintRow(y);

        void PaintRow(int y)
        {
            var dy = y0 + y * step;
            for (var x = 0; x < input.Width; x++)
            {
                var pixel = input.Read(x, y);
                if (pixel.A <= 0) continue;
                var color = RgbGuidedDepth.Rgb(pixel);
                var dx = x0 + x * step;
                FogSample fog = default;
                var resolved = false;
                if (samples > 1)
                {
                    for (var row = 0; row < samples; row++)
                    for (var col = 0; col < samples; col++)
                    {
                        var sx = (float)(dx + (col + .5) * step / samples);
                        var sy = (float)(dy + (row + .5) * step / samples);
                        fog = fog.Add(Evaluate(sx, sy, color, guide: true, ref resolved));
                    }
                    fog = fog.Scale(1f / (samples * samples));
                }
                // Keep the original center sample wherever the footprint does
                // not contain a supported foreground/background separation.
                if (!resolved)
                    fog = Evaluate((float)(dx + .5 * step), (float)(dy + .5 * step), color, guide: false, ref resolved);
                if (fog.Opacity <= 0) continue;
                // Use the actual backdrop color. The guide only supplies the
                // correlation of color and transmission within this footprint.
                var residual = color - fog.Reference;
                var rgb = (color + tint * fog.Opacity - fog.Removed - residual * fog.Opacity +
                    GrayDelta(residual) * fog.Desaturation) * pixel.A;
                destination.Write(x, y, new(rgb.X, rgb.Y, rgb.Z, pixel.A));
            }
        }

        FogSample Evaluate(float x, float y, Vector3 source, bool guide, ref bool resolved)
        {
            var point = sampler.MapPoint(new(x, y));
            if (!(point.X >= 0 && point.X < map.Width && point.Y >= 0 && point.Y < map.Height))
                return new(0, 0, source, default);
            var z = RelativeSceneDepth.Bilinear(map.Depth, map.Width, map.Height, point.X - .5f, point.Y - .5f) - 1;
            if (!float.IsFinite(z)) return new(0, 0, source, default);

            var reference = guide ? edges.Guide(point.X, point.Y) : toSrgb?.Map(source) ?? source;
            if (guide) source = fromSrgb?.Map(reference) ?? reference;
            var pair = edges.At(point.X, point.Y, z, reference);
            // At 1:1 retain the original RGB-guided depth unless the two
            // surfaces account for the optical sample. For an area sample
            // the subsamples already use the registered guide's own colors.
            var ordinary = guide ? z : SampleDepth(map, point, reference, smoothing);
            if (!float.IsFinite(ordinary)) return new(0, 0, source, default);
            var fog = sampler.WithBrush(x, y, curve.At(ordinary));
            var plain = new FogSample(fog, Desaturate(fog), source, Remove(source, fog));
            if (pair.Confidence <= 0) return plain;
            resolved = true;

            var a = sampler.WithBrush(x, y, curve.At(pair.Near));
            var b = sampler.WithBrush(x, y, curve.At(pair.Far));
            var w = pair.Distant;
            // Change the roll-off of fractional coverage without moving either
            // solid surface or the center of its silhouette.
            w += (1 - 2 * smoothing) * w * (1 - w) * (2 * w - 1);
            var farColor = fromSrgb?.Map(pair.FarColor) ?? pair.FarColor;
            // An almost entirely distant sample supplies a better estimate
            // of its own texture than the plate outside the silhouette.
            farColor = Vector3.Lerp(farColor, source, SceneDepthSampler.Smooth(.55f, 1, w));
            var mixed = new FogSample(a + (b - a) * w, Desaturate(a) + (Desaturate(b) - Desaturate(a)) * w,
                source, Remove(source, a) + (Remove(farColor, b) - Remove(farColor, a)) * w);
            // Recover fog the single-depth sample missed. An estimate from
            // another part of a textured contour must not clear existing haze.
            if (mixed.Opacity <= fog) return plain;
            return plain.Scale(1 - pair.Confidence).Add(mixed.Scale(pair.Confidence));
        }

        float Desaturate(float fog) => desaturation * fog * (1 - fog);
        Vector3 Remove(Vector3 color, float fog) => color * fog - GrayDelta(color) * Desaturate(fog);
        static Vector3 GrayDelta(Vector3 color) => new Vector3(Vector3.Dot(color, RelativeSceneDepth.Luma)) - color;
    }
}
