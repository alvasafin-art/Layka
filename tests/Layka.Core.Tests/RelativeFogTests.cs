using Layka.IO;
using Layka.Model;
using Layka.Rendering;
using Layka.Vision;
using SkiaSharp;

namespace Layka.Core.Tests;

public class RelativeFogTests
{
    private const int Size = 8;
    private static readonly SceneDepthControls Controls = new()
    {
        FogStart = .76, Density = 2, FogFalloff = 1, FogColor = 0xffffffff, EdgeSmoothing = 0, FogDesaturation = 0
    };

    [Theory]
    [InlineData(.45)]
    [InlineData(.60)]
    [InlineData(.76)]
    [InlineData(.90)]
    public void Fog_grid_keeps_the_fractional_edge_when_the_start_moves(double start)
    {
        using var photo = Pixels.NewColor(Size, Size, ColorDepth.Sixteen);
        photo.Erase(new SKColor(0, 0, 0, 180));
        using var output = Pixels.Clone(photo);
        var controls = Controls with { FogStart = start };
        var effect = Capture(TwoPlanes(fogGrid: true), controls);
        SceneDepthRenderer.Apply(effect, photo, output, 0, 0, 1, parallel: false);
        var pixels = new PixelBuffer(output);
        var solid = 1 - MathF.Exp(-2);
        Assert.InRange(pixels.Read(1, 4).Straight.R, 0, .001f);
        Assert.InRange(pixels.Read(3, 4).Straight.R, .375f * solid - .001f, .375f * solid + .001f);
        Assert.InRange(pixels.Read(4, 4).Straight.R, .625f * solid - .001f, .625f * solid + .001f);
        Assert.InRange(pixels.Read(6, 4).Straight.R, solid - .001f, solid + .001f);
        Assert.Equal(new PixelBuffer(photo).Read(3, 4).A, pixels.Read(3, 4).A);

        using var band = Pixels.NewColor(4, 2, ColorDepth.Sixteen);
        band.Erase(new SKColor(0, 0, 0, 180));
        using var bandResult = Pixels.Clone(band);
        SceneDepthRenderer.Apply(effect, band, bandResult, 2, 3, 1, parallel: true);
        var bandPixels = new PixelBuffer(bandResult);
        for (var x = 0; x < band.Width; x++)
            Assert.Equal(pixels.Read(x + 2, 4), bandPixels.Read(x, 1));
    }

    [Fact]
    public void Reduced_fog_preview_averages_the_rendered_opacity_at_the_edge()
    {
        using var photo = Pixels.NewColor(Size, Size);
        photo.Erase(SKColors.Black);
        var scene = new Document(Size, Size);
        scene.Layers.Add(Layer.Raster("Two planes", photo));
        scene.Layers.Add(new Layer { Kind = LayerKind.Adjustment, SceneDepth = Capture(TwoPlanes(fogGrid: true), Controls) });
        using var full = DocumentRenderer.Flatten(scene);
        using var reduced = Pixels.NewColor(Size / 4, Size / 4);
        DocumentRenderer.Render(scene, reduced, reduced.Info.Rect, new RenderView(.25f, SKPoint.Empty));
        for (var x = 0; x < reduced.Width; x++)
        {
            var average = Enumerable.Range(x * 4, 4).Average(i => full.GetPixel(i, 4).Red);
            Assert.InRange(reduced.GetPixel(x, 1).Red, average - 1, average + 1);
        }
    }

    [Fact]
    public void Saved_legacy_relative_fog_keeps_its_original_renderer()
    {
        using var photo = Pixels.NewColor(Size, Size);
        photo.Erase(SKColors.Black);
        var doc = new Document(Size, Size);
        doc.Layers.Add(Layer.Raster("Two planes", photo));
        doc.Layers.Add(new Layer { Kind = LayerKind.Adjustment, SceneDepth = Capture(TwoPlanes(fogGrid: false), Controls) });
        using var saved = new MemoryStream();
        ProjectFile.Write(doc, saved);
        saved.Position = 0;
        var loaded = ProjectFile.Read(saved);
        Assert.False(RelativeSceneDepth.IsFogGrid(loaded.Layers[1].SceneDepth!.Map));
        using var render = DocumentRenderer.Flatten(loaded);
        Assert.Equal(SKColors.Black, render.GetPixel(3, 4));
        Assert.True(render.GetPixel(6, 4).Red > 200);
    }

    [Fact]
    public void A_wide_fog_grid_round_trips_without_resizing_the_prediction()
    {
        const int height = 28;
        var width = RelativeSceneDepth.MaximumNetworkEdge;
        var depth = Enumerable.Repeat(1.4f, width * height).ToArray();
        depth[^1] = 1.9f;
        var map = new MoGeMap(width, height, 1, depth, new float[depth.Length * 3])
        {
            ModelSha256 = RelativeSceneDepth.FogGridFingerprint(SceneDepthDetail.Standard)
        };
        using var stream = new MemoryStream();
        SceneDepthAsset.Write(stream, map);
        stream.Position = 0;
        var restored = SceneDepthAsset.Read(stream, stream.Length);
        Assert.True(RelativeSceneDepth.IsFogGrid(restored));
        Assert.Equal((width, height), (restored.Width, restored.Height));
        Assert.Equal(depth, restored.Depth);
    }

    [Fact]
    public void Different_maps_of_the_same_photo_round_trip_independently()
    {
        using var photo = Pixels.NewColor(Size, Size);
        photo.Erase(SKColors.Black);
        var source = new string('a', 64);
        var raw = TwoPlanes(fogGrid: true);
        raw.SourceSha256 = source;
        var refined = TwoPlanes(fogGrid: false);
        refined.SourceSha256 = source;
        var doc = new Document(Size, Size);
        doc.Layers.Add(Layer.Raster("Two planes", photo));
        doc.Layers.Add(new Layer { Kind = LayerKind.Adjustment, SceneDepth = Capture(raw, Controls) });
        doc.Layers.Add(new Layer
        {
            Kind = LayerKind.Adjustment,
            SceneDepth = SceneDepthEffect.Capture(SceneDepthKind.FocusBlur, Controls, refined, null,
                Size, Size, Size, Size, 0, SKMatrix.Identity)
        });
        using var stream = new MemoryStream();
        ProjectFile.Write(doc, stream);
        stream.Position = 0;
        var restored = ProjectFile.Read(stream);
        Assert.True(RelativeSceneDepth.IsFogGrid(restored.Layers[1].SceneDepth!.Map));
        Assert.False(RelativeSceneDepth.IsFogGrid(restored.Layers[2].SceneDepth!.Map));
    }

    private static SceneDepthEffect Capture(MoGeMap map, SceneDepthControls controls) =>
        SceneDepthEffect.Capture(SceneDepthKind.Fog, controls, map, null, Size, Size, Size, Size, 0, SKMatrix.Identity);

    private static MoGeMap TwoPlanes(bool fogGrid) =>
        new(2, 2, 1, [1.2f, 2, 1.2f, 2], new float[12])
        {
            ModelSha256 = fogGrid ? RelativeSceneDepth.FogGridFingerprint(SceneDepthDetail.Standard) : RelativeSceneDepth.Hash
        };
}
