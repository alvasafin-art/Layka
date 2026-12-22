using System.Numerics;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Vision;

/// <summary>Estimate receivers once on the light analysis grid, independently of the lamps and their brush masks.</summary>
internal static partial class SceneLightValidity
{
    internal static byte[] Build(SKBitmap image, float[] far, float[] normals, bool hasInfinity, CancellationToken cancellation)
    {
        var width = image.Width;
        var height = image.Height;
        var pixels = new PixelBuffer(image);
        var validity = new byte[far.Length];
        var radius = Math.Max(1, Math.Max(width, height) / 200);
        var sum = Vector3.Zero;
        var count = 0;
        var subject = 0;
        var infinity = 0;
        var top = Math.Max(1, height / 3);
        var band = Math.Max(1, width / 10);

        // Learn the background colour from quiet, distant areas, ignoring the subject and fine detail.
        for (var y = 0; y < Math.Min(height, 2 * top); y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (var x = 0; x < width; x++)
            {
                var i = y * width + x;
                var d = Disparity(i);
                // A receding floor against a blank wall is not an isolated foreground subject.
                if (d > .3f && normals[i * 3 + 1] > -.65f) subject++;
                if (y < top && d < .001f) infinity++;
                if (d > .27f) continue;
                var color = Color(x, y);
                if (!Quiet(x, y, color)) continue;
                sum += color;
                count++;
            }
        }

        var mean = sum / Math.Max(1, count);
        var backdrop = count > far.Length * .2f && subject > far.Length * .03f && SurroundsSubject();
        var sky = hasInfinity && infinity > width * top * .04f;
        if (!backdrop && !sky)
        {
            Array.Fill(validity, byte.MaxValue);
            Adapt(validity, far, normals, width, height, backdrop, cancellation);
            return validity;
        }

        for (var y = 0; y < height; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (var x = 0; x < width; x++)
            {
                var i = y * width + x;
                var d = Disparity(i);
                var color = Color(x, y);
                var weight = 1f;
                if (backdrop)
                {
                    // A floor can share the backdrop colour. Keep upward-facing surfaces and
                    // recover fine contrasting details where estimated depth bleeds across an edge.
                    var floor = Smooth(.45f, .85f, -normals[i * 3 + 1]);
                    var distance = Vector3.Distance(color, mean);
                    var detail = Smooth(.16f, .36f, distance) * Smooth(.025f, .13f, d);
                    var match = 1 - Smooth(.09f, .22f, distance);
                    var surface = Smooth(.23f + .2f * match, .35f + .18f * match, d);
                    weight = Math.Max(floor, Math.Max(surface, detail));
                }
                else
                {
                    // Allow a wider transition for blue haze. Keep geometry even when a distant
                    // facade is only just in front of the zero-disparity plateau.
                    var blue = Smooth(.02f, .12f, color.Z - color.X) * Smooth(.30f, .60f, color.Z);
                    weight = Smooth(.004f + .035f * blue, .027f + .045f * blue, d);
                }
                validity[i] = (byte)MathF.Round(255 * weight);
            }
        }
        if (backdrop) Adapt(validity, far, normals, width, height, backdrop, cancellation);
        return validity;

        float Disparity(int i) => 1 - far[i];

        Vector3 Color(int x, int y)
        {
            var pixel = pixels.Read(x, y);
            return new(pixel.R, pixel.G, pixel.B);
        }

        bool Quiet(int x, int y, Vector3 c) =>
            Vector3.DistanceSquared(c, Color(Math.Max(0, x - radius), y)) < .005f &&
            Vector3.DistanceSquared(c, Color(x, Math.Max(0, y - radius))) < .005f;

        // One smooth wall or an expanse of floor is insufficient evidence for a studio backdrop.
        bool SurroundsSubject()
        {
            int above = 0, left = 0, right = 0;
            for (var y = 0; y < Math.Min(height, top * 2); y++)
            {
                cancellation.ThrowIfCancellationRequested();
                for (var x = 0; x < width; x++)
                {
                    if (y >= top && x >= band && x < width - band) continue;
                    if (Disparity(y * width + x) > .27f) continue;
                    var c = Color(x, y);
                    if (Vector3.DistanceSquared(c, mean) > .0625f || !Quiet(x, y, c)) continue;
                    if (y < top) above++;
                    else if (x < band) left++;
                    else right++;
                }
            }
            return above > width * top * .48f && Math.Min(left, right) > band * top * .46f;
        }
    }

    private static float Smooth(float low, float high, float value)
    {
        var t = Math.Clamp((value - low) / (high - low), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
