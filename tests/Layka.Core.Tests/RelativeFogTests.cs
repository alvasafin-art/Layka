using System.Numerics;
using Layka.ColorManagement;
using Layka.Model;
using Layka.Rendering;
using Layka.Vision;
using SkiaSharp;
using Xunit;

namespace Layka.Core.Tests;

public class RelativeFogTests
{
    private const int Width = 48, Height = 16, Edge = 18;
    private static readonly Vector3 Front = new(.83f, .10f, .16f);
    private static readonly Vector3 Back = new(.08f, .28f, .48f);
    private static readonly Vector3 Tint = new(201 / 255f, 211 / 255f, 221 / 255f);
    private static readonly SceneDepthControls Controls = new()
    {
        FogStart = .76, Density = 2, FogColor = 0xffc9d3dd, EdgeSmoothing = .5, FogDesaturation = .3
    };

    [Fact]
    public void Fog_start_keeps_the_original_density_curve_on_unmixed_surfaces()
    {
        using var photo = Pixels.NewColor(Width, Height);
        using var first = Pixels.NewLike(photo);
        using var second = Pixels.NewLike(photo);
        using var clear = Pixels.NewLike(photo);
        photo.Erase(SKColors.Black);
        var map = Map(x => x < Width / 2 ? .8f : 1, _ => Back);
        var controls = Controls with { FogFalloff = 1.6, FogColor = 0xffffffff, FogDesaturation = 0 };
        Render(Effect(map, controls with { FogStart = .20 }), photo, first);
        Render(Effect(map, controls), photo, second);
        Render(Effect(map, controls with { FogStart = 1 }), photo, clear);
        var expected = 255 * (1 - MathF.Exp(-(float)controls.Density));
        Assert.InRange(second.GetPixel(36, 4).Blue, expected - 1, expected + 1);
        Assert.Equal(first.GetPixel(36, 4), second.GetPixel(36, 4));
        var middle = 255 * Opacity(.8f, controls);
        Assert.InRange(second.GetPixel(10, 4).Blue, middle - 1, middle + 1);
        Assert.True(first.GetPixel(10, 4).Blue > second.GetPixel(10, 4).Blue);
        Assert.Equal(SKColors.Black, clear.GetPixel(36, 4));
    }

    [Theory]
    [InlineData(.45)]
    [InlineData(.60)]
    [InlineData(.76)]
    [InlineData(.90)]
    public void Moving_fog_start_does_not_create_a_gap_at_the_visible_silhouette(double start)
    {
        // The color contour is narrow while the network spreads the depth
        // transition across both the object and several background pixels.
        using var photo = Pixels.NewWorkingColor(Width, Height, ColorDepth.Sixteen, RgbProfile.Srgb);
        Fill(photo, x => x < Edge ? Front : x == Edge ? Vector3.Lerp(Front, Back, .35f) : Back, .72f);
        using var output = Pixels.NewLike(photo);
        var map = Map(x => .2f + .8f * Math.Clamp((x - Edge + 3) / 7f, 0, 1),
            x => x < Edge ? Front : x == Edge ? Vector3.Lerp(Front, Back, .35f) : Back);
        var settings = Controls with { FogStart = start };
        var effect = Effect(map, settings);
        Render(effect, photo, output);
        var pixels = new PixelBuffer(output);
        var distant = Apply(Back, 1, settings);
        AssertColor(Front, pixels.Read(Edge - 1, 4));
        AssertColor(Vector3.Lerp(Front, distant, .35f), pixels.Read(Edge, 4));
        AssertColor(distant, pixels.Read(Edge + 1, 4));
        AssertColor(distant, pixels.Read(Edge + 3, 4));

        // A separately rendered strip uses the same registered geometry and
        // leaves the premultiplied alpha of the original sample intact.
        using var band = Pixels.NewWorkingColor(9, 3, ColorDepth.Sixteen, RgbProfile.Srgb);
        Fill(band, x => x < 3 ? Front : x == 3 ? Vector3.Lerp(Front, Back, .35f) : Back, .72f);
        using var renderedBand = Pixels.NewLike(band);
        Render(effect, band, renderedBand, Edge - 3, 3, parallel: true);
        var bandPixels = new PixelBuffer(renderedBand);
        for (var x = 0; x < band.Width; x++)
            Assert.Equal(pixels.Read(Edge - 3 + x, 4), bandPixels.Read(x, 1));
    }

    [Fact]
    public void A_color_seam_on_a_continuous_depth_gradient_does_not_split_the_surface()
    {
        using var photo = Pixels.NewWorkingColor(Width, Height, ColorDepth.Sixteen, RgbProfile.Srgb);
        Fill(photo, x => x < Edge ? Front : Back, .72f);
        using var output = Pixels.NewLike(photo);
        float Depth(int x) => .15f + x * .017f;
        var map = Map(Depth, x => x < Edge ? Front : Back);
        var controls = Controls with { FogStart = .12, EdgeSmoothing = 0 };
        Render(Effect(map, controls), photo, output);
        var pixels = new PixelBuffer(output);
        for (var x = Edge - 6; x <= Edge + 6; x++)
            AssertColor(Apply(x < Edge ? Front : Back, Depth(x), controls), pixels.Read(x, 4), .002f);
    }

    [Fact]
    public void Reduced_render_matches_a_reduction_of_full_resolution_fog_at_the_silhouette()
    {
        using var photo = Pixels.NewColor(Width, Height);
        Fill(photo, x => x < Edge ? Front : Back, 1);
        var map = Map(x => .2f + .8f * Math.Clamp((x - Edge + 4) / 8f, 0, 1), x => x < Edge ? Front : Back);
        var scene = new Document(Width, Height);
        scene.Layers.Add(Layer.Raster("Two planes", photo));
        scene.Layers.Add(new Layer { Kind = LayerKind.Adjustment, SceneDepth = Effect(map, Controls) });
        using var full = DocumentRenderer.Flatten(scene);
        using var reduced = Pixels.NewColor(Width / 4, Height / 4);
        DocumentRenderer.Render(scene, reduced, reduced.Info.Rect, new RenderView(.25f, SKPoint.Empty));
        var pixel = reduced.GetPixel(Edge / 4, 1);
        var fullPixels = Enumerable.Range(Edge - 2, 4).Select(x => full.GetPixel(x, 5)).ToArray();
        Between(pixel.Red, fullPixels.Average(c => c.Red));
        Between(pixel.Green, fullPixels.Average(c => c.Green));
        Between(pixel.Blue, fullPixels.Average(c => c.Blue));
        Assert.Equal((byte)255, pixel.Alpha);

        static void Between(byte value, double average) => Assert.InRange((double)value, average - 3, average + 3);
    }

    private static MoGeMap Map(Func<int, float> depth, Func<int, Vector3> color)
    {
        var depths = new float[Width * Height];
        var guide = new float[depths.Length * 3];
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            var i = y * Width + x;
            depths[i] = 1 + depth(x);
            var rgb = color(x);
            (guide[i * 3], guide[i * 3 + 1], guide[i * 3 + 2]) = (rgb.X, rgb.Y, rgb.Z);
        }
        return new(Width, Height, 1, depths, guide) { ModelSha256 = RelativeSceneDepth.Hash };
    }

    private static void Fill(SKBitmap image, Func<int, Vector3> color, float alpha)
    {
        var pixels = new PixelBuffer(image);
        for (var y = 0; y < image.Height; y++)
        for (var x = 0; x < image.Width; x++)
        {
            var rgb = color(x) * alpha;
            pixels.Write(x, y, new(rgb.X, rgb.Y, rgb.Z, alpha));
        }
    }

    private static SceneDepthEffect Effect(MoGeMap map, SceneDepthControls controls) =>
        SceneDepthEffect.Capture(SceneDepthKind.Fog, controls, map, null, Width, Height, Width, Height, 0, SKMatrix.Identity);

    private static void Render(SceneDepthEffect effect, SKBitmap photo, SKBitmap output, double x = 0, double y = 0, bool parallel = false)
    {
        using (var canvas = new SKCanvas(output)) canvas.DrawBitmap(photo, 0, 0);
        SceneDepthRenderer.Apply(effect, photo, output, x, y, 1, parallel);
    }

    private static Vector3 Apply(Vector3 color, float depth, SceneDepthControls settings)
    {
        var opacity = Opacity(depth, settings);
        var gray = new Vector3(Vector3.Dot(color, RelativeSceneDepth.Luma));
        return Vector3.Lerp(Vector3.Lerp(color, gray, (float)settings.FogDesaturation * opacity), Tint, opacity);
    }

    private static float Opacity(float depth, SceneDepthControls settings) =>
        (float)(1 - Math.Exp(-settings.Density *
            Math.Pow(Math.Clamp((depth - settings.FogStart) / Math.Max(.001, 1 - settings.FogStart), 0, 1), settings.FogFalloff)));

    private static void AssertColor(Vector3 expected, PixelValue pixel, float tolerance = .018f)
    {
        Assert.InRange(pixel.A, .7199f, .7201f);
        var actual = pixel.Straight;
        Assert.InRange(Vector3.Distance(expected, new(actual.R, actual.G, actual.B)), 0, tolerance);
    }
}
