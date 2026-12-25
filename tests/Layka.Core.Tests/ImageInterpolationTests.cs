using Layka.ColorManagement;
using Layka.Editing;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Core.Tests;

public class ImageInterpolationTests
{
    [Fact]
    public void Nearest_keeps_edges_and_default_sampling_is_unchanged()
    {
        using var source = Pixels.NewColor(2, 1);
        source.SetPixel(0, 0, SKColors.Red);
        using var nearest = EditorSession.Resample(source, 8, 1, ImageInterpolation.Nearest);
        Assert.Equal(SKColors.Red, nearest.GetPixel(3, 0));
        Assert.Equal(0, nearest.GetPixel(4, 0).Alpha);
        using var original = EditorSession.Resample(source, 8, 1);
        using var cubic = EditorSession.Resample(source, 8, 1, ImageInterpolation.Bicubic);
        Assert.True(original.GetPixelSpan().SequenceEqual(cubic.GetPixelSpan()));
        foreach (var mode in new[] { ImageInterpolation.Bilinear, ImageInterpolation.Bicubic, ImageInterpolation.Lanczos })
        {
            using var frame = EditorSession.Resample(source, 8, 1, mode);
            Assert.InRange(frame.GetPixel(4, 0).Alpha, 1, 254);
            Assert.Equal(255, frame.GetPixel(4, 0).Red);
        }
    }

    [Theory]
    [InlineData(3, 8)]
    [InlineData(8, 3)]
    [InlineData(1, 1)]
    public void Lanczos_preserves_masks_precision_and_profile(int w, int h)
    {
        using var mask = Pixels.NewMask(5, 5, 122);
        using var scaled = EditorSession.Resample(mask, w, h, ImageInterpolation.Lanczos);
        Assert.Equal(SKColorType.Alpha8, scaled.ColorType);
        Assert.All(scaled.GetPixelSpan().ToArray(), b => Assert.Equal(122, b));
        var session = EditorSession.NewCanvas(5, 5, null, ColorDepth.Sixteen, null, RgbProfile.DisplayP3);
        var bitmap = session.Document.AllLayers().Single().Pixels!;
        var input = new PixelBuffer(bitmap);
        for (var y = 0; y < 5; y++)
        for (var x = 0; x < 5; x++)
            input.Write(x, y, new(0.12345f, 0, 0, 0.50012f));
        session.ResizeImage(w, h, 100, ImageInterpolation.Lanczos);
        var result = session.Document.AllLayers().Single().Pixels!;
        Assert.Equal(SKColorType.RgbaF32, result.ColorType);
        Assert.Equal(RgbProfile.DisplayP3, Pixels.ProfileOf(result));
        var pixel = new PixelBuffer(result).Read(w - 1, h - 1);
        Assert.Equal(0.12345f, pixel.R, 5);
        Assert.Equal(0.50012f, pixel.A, 5);
        session.Undo();
        Assert.Equal(5, session.Document.Width);
    }
}
