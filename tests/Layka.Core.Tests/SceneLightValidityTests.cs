using Layka.IO;
using Layka.Model;
using Layka.Rendering;
using Layka.Vision;
using SkiaSharp;

namespace Layka.Core.Tests;

public sealed class SceneLightValidityTests
{
    [Fact]
    public void Zero_disparity_sky_is_distinct_from_a_far_wall_with_the_same_normalized_depth()
    {
        using var source = Pixels.NewColor(60, 60);
        source.Erase(SKColors.LightBlue);
        var depth = Enumerable.Repeat(1 / .33f, 3600).ToArray();
        var normal = Front(3600);
        for (var i = 0; i < depth.Length; i++)
        {
            if (i % 60 is 29 or 30) depth[i] = 2; // narrow structure crossing the sky
            if (i / 60 >= 42)
            {
                depth[i] = 1;
                normal[i * 3 + 1] = -1;
                normal[i * 3 + 2] = 0;
            }
        }
        var sky = SceneLightValidity.Build(source, depth, normal, true, default);
        Assert.Equal(0, sky[10]);
        Assert.Equal(255, sky[29]);
        Assert.Equal(255, sky[^1]);

        var room = SceneLightValidity.Build(source, depth, normal, false, default);
        Assert.All(room, value => Assert.Equal(255, value));
    }

    [Theory]
    [InlineData(0xff160f10u)]
    [InlineData(0xff88ab85u)]
    public void Smooth_backdrop_surrounding_a_subject_excludes_neither_the_subject_nor_the_floor(uint color)
    {
        using var source = Pixels.NewColor(60, 60);
        source.Erase(new SKColor(color));
        var normal = Front(3600);
        var depth = Enumerable.Repeat(2.6f, 3600).ToArray();
        for (var y = 15; y < 48; y++)
        for (var x = 20; x < 40; x++) depth[y * 60 + x] = 1.1f;
        for (var i = 48 * 60; i < depth.Length; i++)
        {
            normal[i * 3 + 1] = -1;
            normal[i * 3 + 2] = 0;
        }
        var mask = SceneLightValidity.Build(source, depth, normal, false, default);
        Assert.Equal(0, mask[10]);
        Assert.Equal(0, mask[30 * 60 + 55]);
        Assert.Equal(255, mask[30 * 60 + 30]);
        Assert.Equal(255, mask[^1]);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => SceneLightValidity.Build(source, depth, normal, false, cancelled.Token));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Roundtrip_keeps_legacy_light_and_modulates_both_new_lamps_once(int version)
    {
        const int size = 12;
        var model = SceneLightNormalModel.MarigoldInt8;
        var map = new MoGeMap(size, size, 10, Enumerable.Repeat(1f, size * size).ToArray(), Front(size * size))
        {
            ModelSha256 = SceneLightAnalysis.Fingerprint(model, version),
            LightValidity = version == 1 ? null : Enumerable.Range(0, size * size)
                .Select(i => (byte)(i % size < 4 ? 0 : i % size < 8 ? 128 : 255)).ToArray()
        };
        using var data = new MemoryStream();
        SceneDepthAsset.Write(data, map);
        Assert.Equal(SceneDepthAsset.Size(map), data.Length);
        data.Position = 0;
        var loaded = SceneDepthAsset.Read(data, data.Length);
        Assert.Equal(map.LightValidity, loaded.LightValidity);
        Assert.Equal(version == 2, SceneLightAnalysis.UsesModel(loaded, model));
        data.Position = 0;
        Assert.Throws<InvalidDataException>(() => SceneDepthAsset.Read(data, data.Length - 1));

        var lamp = new SceneLightControls { Directional = true, Direction = new(0, 0), Intensity = 1, Color = 0xffff0000 };
        var controls = new SceneDepthControls { Light = lamp, AdditionalLights = [lamp with { Color = 0xff00ff00 }] };
        var effect = SceneDepthEffect.Capture(SceneDepthKind.SceneLight, controls, loaded, null, size, size, size, size, 0, SKMatrix.Identity);
        using var source = Pixels.NewColor(size, size);
        source.Erase(new SKColor(64, 64, 64));
        using var output = Pixels.Clone(source);
        SceneLightRenderer.Apply(effect, source, output, 0, 0, 1, false);
        Assert.Equal(new SKColor(128, 128, 64), output.GetPixel(10, 6));
        Assert.Equal(version == 1 ? new SKColor(128, 128, 64) : new SKColor(96, 96, 64), output.GetPixel(6, 6));
        Assert.Equal(version == 1 ? new SKColor(128, 128, 64) : source.GetPixel(1, 6), output.GetPixel(1, 6));

        var painted = effect.Paint(new(10, 6), new(10, 6), 2, reveal: false);
        using var brush = painted.Brush;
        SceneLightRenderer.Apply(painted, source, output, 0, 0, 1, true);
        Assert.Equal(new SKColor(64, 128, 64), output.GetPixel(10, 6));
    }

    private static float[] Front(int size) => Enumerable.Range(0, 3 * size).Select(i => i % 3 == 2 ? -1f : 0f).ToArray();
}
