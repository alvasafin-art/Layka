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
        var depth = Enumerable.Repeat(1f, 3600).ToArray();
        var normal = Front(3600);
        for (var i = 0; i < depth.Length; i++)
        {
            if (i % 60 is 29 or 30) depth[i] = .75f; // narrow structure crossing the sky
            if (i / 60 >= 42)
            {
                depth[i] = 0;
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
        var depth = Enumerable.Repeat(.92f, 3600).ToArray();
        for (var y = 15; y < 48; y++)
        for (var x = 20; x < 40; x++) depth[y * 60 + x] = .1f;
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
    [InlineData(3)]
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
        Assert.Equal(version == 3, SceneLightAnalysis.UsesModel(loaded, model));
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

    [Fact]
    public void Patterned_background_requires_an_isolated_subject_and_preserves_the_floor()
    {
        const int w = 60;
        using var photo = Pixels.NewColor(w, w);
        var normal = Front(w * w);
        var far = Enumerable.Repeat(.95f, w * w).ToArray();
        for (var y = 0; y < w; y++)
        for (var x = 0; x < w; x++)
        {
            var i = y * w + x;
            photo.SetPixel(x, y, (x + y) % 2 == 0 ? SKColors.Black : SKColors.White);
            if (y < 45) continue;
            normal[3 * i + 1] = -1;
            normal[3 * i + 2] = 0;
            far[i] = .75f;
        }
        Assert.All(SceneLightValidity.Build(photo, far, normal, false, default), v => Assert.Equal(255, v));
        for (var y = 10; y < 45; y++)
        for (var x = 15; x < 45; x++) far[y * w + x] = .12f;
        var mask = SceneLightValidity.Build(photo, far, normal, false, default);
        Assert.Equal(0, mask[20 * w + 5]);
        Assert.Equal(255, mask[20 * w + 25]);
        Assert.Equal(255, mask[^1]);
    }

    [Fact]
    public void Edge_correction_requires_a_stable_background_and_a_normal_jump()
    {
        byte[] mask = [0, 0, 0, 0, 0, 100, 255, 255, 255, 255, 255, 255];
        var far = Enumerable.Range(0, 12).Select(i => i < 6 ? 1f : 0f).ToArray();
        var normals = Front(12);
        byte[] Refine() => SceneLightValidity.Refine(mask, far, normals, 12, 1, default);
        Assert.Equal(mask, Refine());
        for (var i = 6; i < 12; i++)
        {
            normals[3 * i] = 1;
            normals[3 * i + 2] = 0;
        }
        var corrected = Refine();
        Assert.Equal(0, corrected[5]);
        Assert.Equal(255, corrected[6]);
        far[2] = 0;
        Assert.Equal(mask, Refine());
    }

    [Fact]
    public void Fill_preserves_the_subject_and_depth_only_can_override_the_automatic_mask_per_lamp()
    {
        var lamp = new SceneLightControls { Directional = true, Direction = new(0, 0), Intensity = 1, Color = 0xffff0000 };
        var fill = lamp with { Coverage = LightCoverage.SubjectAndBackground, BackgroundFill = .5f };
        Assert.Equal(Render(new() { Light = lamp }), Render(new() { Light = fill with { BackgroundFill = 0 } }));
        var pixels = Render(new() { Light = fill });
        Assert.Equal(128, pixels[0].Red);
        Assert.Equal(96, pixels[1].Red);
        Assert.Equal(128, pixels[2].Red);
        Assert.Equal(96, pixels[3].Red);
        var green = lamp with { Coverage = LightCoverage.DepthOnly, Reach = .5f, Color = 0xff00ff00 };
        var mixed = Render(new() { Light = fill with { Reach = .5f }, AdditionalLights = [green] });
        Assert.Equal(new SKColor(128, 128, 64), mixed[0]);
        Assert.Equal(new SKColor(96, 128, 64), mixed[1]);
        Assert.Equal(new SKColor(128, 64, 64), mixed[2]);
        Assert.Equal(new SKColor(64, 64, 64), mixed[3]);
    }

    [Fact]
    public void Exposure_is_applied_once_to_the_base_even_without_light_and_has_an_independent_boundary()
    {
        var off = new SceneLightControls { Directional = true, Direction = new(0, 0), Intensity = 0 };
        var settings = new SceneDepthControls { Light = off, AdditionalLights = [off], Exposure = new() { Subject = -2 } };
        var linked = Render(settings);
        Assert.All(linked, c => Assert.InRange(c.Red, (byte)29, (byte)31));
        var split = settings.Exposure with { Linked = false, Subject = 0, Background = -2 };
        var automatic = Render(settings with { Exposure = split });
        Assert.Equal(64, automatic[0].Red);
        Assert.Equal(linked[1], automatic[1]);
        Assert.Equal(64, automatic[2].Red);
        var depth = Render(settings with { Exposure = split with { Region = ExposureRegion.DepthOnly } });
        Assert.Equal(64, depth[1].Red);
        Assert.Equal(linked[2], depth[2]);
        var clipped = Render(settings with { Exposure = split with { Region = ExposureRegion.SubjectWithinDepth } });
        Assert.Equal(64, clipped[0].Red);
        Assert.Equal(linked[1], clipped[1]);
        Assert.Equal(linked[2], clipped[2]);
        var relit = Render(settings with { Light = off with { Intensity = 1, Color = 0xffff0000 } });
        Assert.InRange(relit[0].Red, (byte)115, (byte)118);
        Assert.Equal(linked[0].Green, relit[0].Green);
    }

    [Fact]
    public void Invalid_settings_fall_back_to_automatic_and_positive_exposure_protects_highlights()
    {
        var controls = new SceneDepthControls
        {
            Light = new() { Directional = true, Intensity = 0, Coverage = (LightCoverage)999, Reach = float.NaN, DepthSoftness = 0 },
            Exposure = new() { Subject = 100, Background = float.NaN, Region = (ExposureRegion)999, Split = float.NaN }
        }.Validated();
        Assert.Equal(LightCoverage.Automatic, controls.Light!.Coverage);
        Assert.Equal(1, controls.Light.Reach);
        Assert.Equal(.01f, controls.Light.DepthSoftness);
        Assert.Equal(new SceneExposure { Subject = 2, Background = 2 }, controls.Exposure);
        var pixels = Render(controls, 200);
        Assert.All(pixels, pixel => Assert.InRange(pixel.Red, (byte)230, (byte)249));
    }

    private static SKColor[] Render(SceneDepthControls controls, byte gray = 64)
    {
        // Two near pixels and two distant ones, each pair containing one masked pixel.
        var map = new MoGeMap(4, 1, 10, [1, 1, 3, 3], Front(4)) { LightValidity = [255, 0, 255, 0] };
        var effect = SceneDepthEffect.Capture(SceneDepthKind.SceneLight, controls, map, null, 4, 1, 4, 1, 0, SKMatrix.Identity);
        using var source = Pixels.NewColor(4, 1);
        source.Erase(new SKColor(gray, gray, gray));
        using var output = Pixels.Clone(source);
        SceneLightRenderer.Apply(effect, source, output, 0, 0, 1, false);
        return output.Pixels;
    }

    private static float[] Front(int size) => Enumerable.Range(0, 3 * size).Select(i => i % 3 == 2 ? -1f : 0f).ToArray();
}
