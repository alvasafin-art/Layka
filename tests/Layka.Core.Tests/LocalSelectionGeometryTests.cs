using Layka.Rendering;
using Layka.Editing;
using Layka.ColorManagement;
using Layka.Model;
using Layka.Selections;
using Layka.Vision;
using SkiaSharp;

namespace Layka.Core.Tests;

public class LocalSelectionGeometryTests
{
    public sealed class NativeSelectionCiFactAttribute : FactAttribute
    {
        public NativeSelectionCiFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("LAYKA_TEST_NATIVE_SELECTION") != "1")
                Skip = "Requires pinned selection models.";
        }
    }

    [Fact]
    public async Task Cancelled_and_outside_boxes_leave_the_old_selection_intact()
    {
        var session = EditorSession.NewCanvas(320, 240, SKColors.White);
        session.SelectRect(new SKRect(0, 0, 20, 20));
        var previous = session.Selection;
        var history = session.History.Count;
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.SelectLocalObjectAsync(null, new(60, 20, 260, 200), ObjectSelectionProfile.Normal, SelectionMode.Replace, cancel.Token));
        await session.SelectLocalObjectAsync(null, new(-20, -20, -1, -1), ObjectSelectionProfile.Normal, SelectionMode.Replace);
        Assert.Same(previous, session.Selection); Assert.Equal(history, session.History.Count);
    }

    [NativeSelectionCiFact]
    public void Selection_downloads_have_verified_file_pins()
    {
        var files = LocalSelectionModels.Selection.Concat(LocalSelectionModels.Background)
            .Append(LocalSelectionModels.Openings).Distinct().ToArray();
        Assert.Equal(5, files.Length);
        foreach (var model in files)
        {
            Assert.True(model.Verify(), model.File);
            Assert.StartsWith("https://", model.Url);
            Assert.False((model with { Sha256 = new string('0', 64) }).Verify());
            Assert.False((model with { Bytes = 1 }).Verify());
        }
        var wrong = LocalSelectionModels.Matting with { Sha256 = new string('f', 64) };
        Assert.Throws<InvalidDataException>(() => ModelRunner.RunImage(wrong, new float[3], 1, 1, preferGpu: false));
        var absent = LocalSelectionModels.Matting with { File = "absent.onnx" };
        Assert.Throws<InvalidDataException>(() => ModelRunner.RunImage(absent, new float[3], 1, 1, preferGpu: false));
    }

    [NativeSelectionCiFact]
    public void Depth_prefers_a_prompted_instance_and_uses_the_V1_prior_without_a_valid_box()
    {
        using var photo = Pixels.NewColor(192, 128);
        photo.Erase(SKColors.White);
        using (var canvas = new SKCanvas(photo))
        using (var paint = new SKPaint { Color = SKColors.DarkRed })
        {
            canvas.DrawCircle(48, 64, 32, paint);
            canvas.DrawCircle(144, 64, 32, paint);
        }
        using var expected = LocalSelectionRuntime.Matte(photo, default);
        using var automatic = WideBandDepthCoverage.Propose(photo, null, 1, default);
        using var invalid = WideBandDepthCoverage.Propose(photo, new(-12, -12, -2, -2), 1, default);
        Assert.Equal(expected.Bytes, automatic!.Bytes);
        Assert.Equal(expected.Bytes, invalid!.Bytes);
        using var selected = WideBandDepthCoverage.Propose(photo, new(16, 48, 176, 208), .5, default);
        Assert.Equal(255, selected!.GetPixel(48, 64).Alpha);
        Assert.Equal(0, selected.GetPixel(144, 64).Alpha);
        Assert.ThrowsAny<OperationCanceledException>(() =>
            WideBandDepthCoverage.Propose(photo, null, 1, new CancellationToken(canceled: true)));
    }

    [NativeSelectionCiFact]
    public void Native_selection_models_are_available_in_the_ci_build()
    {
        Assert.True(LocalSelectionRuntime.CanSelect, "The MobileSAM weights are missing.");
        Assert.True(LocalSelectionRuntime.CanMatte, "The BiRefNet V1 ONNX weights are missing.");
        Assert.True(ModelRunner.CanRun(LocalSelectionModels.Openings), "The BiRefNet V2 FP16 ONNX weights are missing.");
    }

    [NativeSelectionCiFact]
    public void MobileSAM_accepts_weights_in_a_non_ascii_path()
    {
        var directory = Directory.CreateTempSubdirectory("layka-модели-");
        var model = Path.Combine(directory.FullName, PromptModels.MobileSam.Encoder.File);
        try
        {
            File.Copy(PromptModels.MobileSam.Encoder.Path, model);
            using var selection = new Microsoft.ML.OnnxRuntime.InferenceSession(model);
            Assert.NotEmpty(selection.InputMetadata);
            using var image = Pixels.NewColor(160, 120);
            image.Erase(SKColors.White);
            using (var canvas = new SKCanvas(image))
            using (var paint = new SKPaint { Color = SKColors.DarkRed, IsAntialias = true })
                canvas.DrawCircle(80, 60, 34, paint);

            using var mask = LocalSelectionRuntime.Segment(image, new SKPointI(80, 60), null, default);
            Assert.Equal(255, mask.GetPixel(80, 60).Alpha);
            Assert.Equal(0, mask.GetPixel(0, 0).Alpha);
        }
        finally
        {
            File.Delete(model);
            directory.Delete();
        }
    }

    [Fact]
    public void Background_removal_multiplies_existing_alpha_without_altering_rgb_or_profile()
    {
        using var source = Pixels.NewWorkingColor(3, 1, ColorDepth.Sixteen, RgbProfile.DisplayP3);
        source.Erase(new SKColor(210, 120, 40, 192));
        using var matte = Pixels.NewMask(3, 1, 255);
        matte.SetPixel(1, 0, new SKColor(0, 0, 0, 128));
        matte.SetPixel(2, 0, SKColors.Transparent);
        using var cutout = EditorSession.ApplyForegroundAlpha(source, matte);
        Assert.Equal(RgbProfile.DisplayP3, Pixels.ProfileOf(cutout));
        Assert.Equal(SKColorType.RgbaF32, cutout.ColorType);
        Assert.Equal(source.GetPixel(0, 0), cutout.GetPixel(0, 0));
        Assert.InRange(cutout.GetPixel(1, 0).Alpha, 95, 97);
        var before = new PixelBuffer(source).Read(1, 0).Straight;
        var after = new PixelBuffer(cutout).Read(1, 0).Straight;
        Assert.InRange(Math.Abs(after.R - before.R), 0, .0001f);
        Assert.InRange(Math.Abs(after.G - before.G), 0, .0001f);
        Assert.InRange(Math.Abs(after.B - before.B), 0, .0001f);
        Assert.Equal(0, cutout.GetPixel(2, 0).Alpha);
        Assert.Equal(192, source.GetPixel(2, 0).Alpha);
    }

    [Fact]
    public void Openings_can_lower_alpha_only_inside_the_original_selection()
    {
        using var selection = SelectionMask.FromRect(21, 21, new SKRectI(5, 5, 16, 16));
        using var result = Pixels.Clone(selection);
        using var network = Pixels.NewMask(17, 17, 255);
        network.SetPixel(8, 8, new SKColor(0, 0, 0, 40));
        network.SetPixel(3, 3, SKColors.Transparent);
        Assert.True(LocalSelectionGeometry.TransferInside(selection, result, network, new(2, 2, 19, 19), default));
        Assert.Equal(40, result.GetPixel(10, 10).Alpha);
        Assert.Equal(255, result.GetPixel(5, 5).Alpha);
        Assert.Equal(0, result.GetPixel(3, 3).Alpha);
        Assert.Equal(255, selection.GetPixel(10, 10).Alpha);
    }

    public sealed class OpeningsModelFactAttribute : FactAttribute
    {
        public OpeningsModelFactAttribute()
        {
            if (!ModelRunner.CanRun(LocalSelectionModels.Openings)) Skip = "Install BiRefNet V2 Lite DIS5K FP16.";
        }
    }

    [OpeningsModelFact]
    public void Pinned_openings_model_runs_and_keeps_the_outside_and_contour()
    {
        using var photo = Pixels.NewColor(123, 93);
        photo.Erase(SKColors.DarkSlateBlue);
        using (var canvas = new SKCanvas(photo))
        using (var paint = new SKPaint { Color = SKColors.White, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 6 })
            canvas.DrawCircle(61, 46, 25, paint);
        using var selection = SelectionMask.FromEllipse(photo.Width, photo.Height, new(32, 17, 90, 75));
        var historySource = selection.Bytes;
        using var output = LocalSelectionGeometry.RefineOpenings(photo, selection, default);
        Assert.NotNull(output);
        Assert.Equal(selection.GetPixel(0, 0).Alpha, output.GetPixel(0, 0).Alpha);
        Assert.True(output.GetPixel(61, 46).Alpha < selection.GetPixel(61, 46).Alpha);
        Assert.Equal(historySource, selection.Bytes);
    }

    [OpeningsModelFact]
    public async Task Remove_background_applies_the_model_in_one_undo_step()
    {
        var session = EditorSession.NewCanvas(160, 130);
        var photo = Pixels.NewColor(160, 130);
        photo.Erase(SKColors.DarkSlateBlue);
        using (var canvas = new SKCanvas(photo))
        using (var paint = new SKPaint { Color = SKColors.Orange, IsAntialias = true })
            canvas.DrawCircle(80, 65, 36, paint);
        session.AddImageLayer("Photo", photo, new SKPoint(80, 65), fit: false);
        var original = session.ActiveLayer!.Pixels!;
        var history = session.History.Count;
        Assert.True(await session.RemoveBackgroundAsync());
        Assert.Equal(history + 1, session.History.Count);
        Assert.InRange(session.ActiveLayer!.Pixels!.GetPixel(0, 0).Alpha, 0, 30);
        Assert.InRange(session.ActiveLayer.Pixels.GetPixel(80, 65).Alpha, 180, 255);
        session.Undo();
        Assert.Same(original, session.ActiveLayer!.Pixels);
    }
}
