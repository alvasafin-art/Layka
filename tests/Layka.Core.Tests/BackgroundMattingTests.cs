using Layka.ColorManagement;
using Layka.Editing;
using Layka.Model;
using Layka.Rendering;
using Layka.Selections;
using Layka.Vision;
using SkiaSharp;

namespace Layka.Core.Tests;

public class BackgroundMattingTests
{
    [Fact]
    public void Blend_preserves_hard_anchors_and_limits_disagreements()
    {
        using var image = Pixels.NewColor(4, 1);
        image.Erase(SKColors.Red);
        using var prior = SelectionMask.FromRect(4, 1, new(1, 0, 3, 1));
        using var detail = SelectionMask.FromRect(4, 1, new(2, 0, 3, 1));
        detail.SetPixel(3, 0, new SKColor(0, 0, 0, 64));
        using var result = BackgroundMatting.Combine(image, prior, detail, default);
        Assert.Equal(0, result.GetPixel(0, 0).Alpha);
        Assert.InRange(result.GetPixel(1, 0).Alpha, 165, 166);
        Assert.Equal(255, result.GetPixel(2, 0).Alpha);
        Assert.Equal(48, result.GetPixel(3, 0).Alpha);
    }

    [Fact]
    public void Local_colour_fit_recovers_the_mixture_and_cleans_only_soft_pixels()
    {
        using var image = Pixels.NewColor(21, 1);
        for (int x = 0; x < 21; x++)
            image.SetPixel(x, 0, x < 10 ? SKColors.Blue : x == 10 ? new SKColor(128, 0, 127) : SKColors.Red);
        using var prior = SelectionMask.FromRect(21, 1, new(10, 0, 21, 1));
        prior.SetPixel(10, 0, new SKColor(0, 0, 0, 176));
        using var result = BackgroundMatting.Combine(image, prior, prior, default);
        Assert.InRange(result.GetPixel(10, 0).Alpha, 126, 145);
        using var cut = CutoutColors.Apply(image, result, default);
        Assert.True(cut.GetPixel(10, 0).Red > 200);
        Assert.Equal(SKColors.Red, cut.GetPixel(20, 0));
        Assert.Equal(0, cut.GetPixel(1, 0).Alpha);
    }

    [Theory]
    [InlineData(ColorDepth.Eight)]
    [InlineData(ColorDepth.Sixteen)]
    public void Matte_uses_the_original_alpha_and_soft_selection_once(ColorDepth depth)
    {
        using var source = Pixels.NewWorkingColor(3, 1, depth, RgbProfile.DisplayP3);
        source.Erase(new SKColor(210, 120, 40, 192));
        using var matte = Pixels.NewMask(3, 1, 128);
        using var region = Pixels.NewMask(3, 1, 128);
        region.SetPixel(0, 0, SKColors.Transparent);
        region.SetPixel(2, 0, SKColors.White);
        using var output = EditorSession.ApplyCutoutMatte(source, matte, region, default);
        Assert.Equal(RgbProfile.DisplayP3, Pixels.ProfileOf(output));
        Assert.Equal(source.ColorType, output.ColorType);
        Assert.Equal(source.GetPixel(0, 0), output.GetPixel(0, 0));
        Assert.InRange(output.GetPixel(1, 0).Alpha, 143, 145);
        Assert.InRange(output.GetPixel(2, 0).Alpha, 95, 97);
        Assert.Equal(192, source.GetPixel(2, 0).Alpha);
    }

    public sealed class CutoutModelsFactAttribute : FactAttribute
    {
        public CutoutModelsFactAttribute()
        {
            if (!LocalSelectionModels.Background.All(ModelRunner.CanRun))
                Skip = "Requires BiRefNet V1 and ViTMatte.";
        }
    }

    [CutoutModelsFact]
    public async Task Refinement_follows_the_removed_plane_and_its_original_selection()
    {
        var session = EditorSession.NewCanvas(160, 130);
        var photo = Pixels.NewColor(160, 130);
        photo.Erase(SKColors.DarkSlateBlue);
        using (var canvas = new SKCanvas(photo))
        using (var paint = new SKPaint { Color = SKColors.Orange })
            canvas.DrawCircle(80, 65, 36, paint);
        session.AddImageLayer("Photo", photo, new SKPoint(80, 65), fit: false);
        session.SelectRect(new SKRect(0, 0, 80, 130));
        Assert.False(await session.RefineCutoutAsync());
        Assert.True(await session.RemoveBackgroundAsync());
        Assert.True(session.CanCancelBackgroundRemoval);
        var removed = session.ActiveLayer!.Pixels!;
        session.Deselect();
        Assert.True(session.CanRefineCutout);
        Assert.False(session.CanCancelBackgroundRemoval);
        session.Fill(SKColors.White);
        Assert.False(session.CanRefineCutout);
        session.Undo();
        Assert.True(session.CanRefineCutout);
        var history = session.History.Count;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.RefineCutoutAsync(new(true)));
        Assert.False(await session.RefineCutoutAsync(canApply: () => false));
        Assert.Same(removed, session.ActiveLayer!.Pixels);
        Assert.Equal(history, session.History.Count);
        Assert.True(await session.RefineCutoutAsync());
        var refined = session.ActiveLayer!.Pixels!;
        Assert.Equal(history + 1, session.History.Count);
        Assert.False(session.CanRefineCutout);
        Assert.InRange(refined.GetPixel(0, 0).Alpha, 0, 30);
        Assert.Equal(photo.GetPixel(150, 10), refined.GetPixel(150, 10));
        session.Undo();
        Assert.Same(removed, session.ActiveLayer!.Pixels);
        Assert.True(session.CanRefineCutout);
        session.Redo();
        Assert.Same(refined, session.ActiveLayer!.Pixels);
        Assert.False(session.CanRefineCutout);
    }
}
