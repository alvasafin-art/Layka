using System.Numerics;
using System.Runtime.CompilerServices;
using Layka.ColorManagement;
using Layka.Model;
using Layka.Vision;
using SkiaSharp;

namespace Layka.Rendering;

internal static partial class RelativeDepthRenderer
{
    private static readonly ConditionalWeakTable<MoGeMap, FogGridCache> FogGridByMap = new();

    private readonly record struct FogResponse(float Start, float Density, float Falloff)
    {
        public float At(float depth)
        {
            var distance = Math.Clamp((depth - Start) / Math.Max(1e-3f, 1 - Start), 0, 1);
            return 1 - MathF.Exp(-Density * MathF.Pow(distance, Falloff));
        }
    }

    private sealed class FogGridCache
    {
        private readonly Lock gate = new();
        private (FogResponse Response, float[] Opacity)? current;

        public float[] Get(MoGeMap map, FogResponse response)
        {
            lock (gate)
            {
                if (current is { } previous && previous.Response == response) return previous.Opacity;
                // The grid stores opacity, so depth samples from opposite sides
                // of an edge are never averaged before applying the fog threshold.
                var depth = map.Depth;
                var opacity = new float[depth.Length];
                for (var i = 0; i < opacity.Length; i++)
                    opacity[i] = depth[i] > 0 ? response.At(depth[i] - 1) : 0;
                current = (response, opacity);
                return opacity;
            }
        }
    }

    private static void ApplyFogGrid(SceneDepthEffect effect, SKBitmap backdrop, SKBitmap output,
        double x0, double y0, double step, bool parallel)
    {
        var settings = effect.Controls;
        if ((settings.Density <= 0 || settings.FogStart >= 1) && effect.Brush == null) return;
        var map = effect.Map;
        var response = new FogResponse((float)settings.FogStart, (float)settings.Density, (float)settings.FogFalloff);
        var opacity = FogGridByMap.GetValue(map, _ => new()).Get(map, response);
        var sampler = effect.Sampler();
        var input = new PixelBuffer(backdrop);
        var destination = new PixelBuffer(output);
        var tint = FogTint(effect, Pixels.ProfileOf(backdrop));
        var samples = step <= 1 ? 1 : step <= 4 ? 2 : 4;
        var spacing = step / samples;
        var weight = 1f / (samples * samples);
        var desaturation = (float)settings.FogDesaturation;
        if (parallel) Parallel.For(0, input.Height, Row);
        else for (var y = 0; y < input.Height; y++) Row(y);

        void Row(int y)
        {
            for (var x = 0; x < input.Width; x++)
            {
                var pixel = input.Read(x, y);
                if (pixel.A <= 0) continue;
                var left = x0 + x * step;
                var top = y0 + y * step;
                var fog = 0f;
                for (var sy = 0; sy < samples; sy++)
                for (var sx = 0; sx < samples; sx++)
                {
                    var px = (float)(left + (sx + .5) * spacing);
                    var py = (float)(top + (sy + .5) * spacing);
                    var point = sampler.MapPoint(new(px, py));
                    if (!(point.X >= 0 && point.X < map.Width && point.Y >= 0 && point.Y < map.Height)) continue;
                    var amount = RelativeSceneDepth.Bilinear(opacity, map.Width, map.Height, point.X - .5f, point.Y - .5f);
                    fog += sampler.WithBrush(px, py, amount);
                }
                if (fog > 0) destination.Write(x, y, BlendFog(pixel, tint, fog * weight, desaturation));
            }
        }
    }

    private static Vector3 FogTint(SceneDepthEffect effect, RgbProfile profile)
    {
        var settings = effect.Controls;
        var tint = settings.AutoFogColor && settings.SampledAirColor == null
            ? AirByMap.GetValue(effect.Map, m => EstimateAir(m, null)).Color
            : Rgb(settings.AutoFogColor ? settings.SampledAirColor!.Value : settings.FogColor);
        return profile.Equals(RgbProfile.Srgb) ? tint : new EncodedRgbTransform(RgbProfile.Srgb, profile).Map(tint);
    }

    private static PixelValue BlendFog(PixelValue pixel, Vector3 tint, float fog, float desaturation)
    {
        var color = RgbGuidedDepth.Rgb(pixel);
        var rgb = Vector3.Lerp(color, new Vector3(Vector3.Dot(color, RelativeSceneDepth.Luma)), desaturation * fog);
        rgb = Vector3.Lerp(rgb, tint, fog) * pixel.A;
        return new(rgb.X, rgb.Y, rgb.Z, pixel.A);
    }
}
