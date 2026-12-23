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
    public void Matte_can_restore_a_soft_edge_without_losing_a_second_subject()
    {
        using var prior = SelectionMask.FromRect(256, 160, new(20, 20, 100, 140));
        using (var canvas = new SKCanvas(prior))
        using (var paint = new SKPaint { Color = SKColors.White })
        {
            canvas.DrawRect(165, 40, 70, 80, paint);
            canvas.DrawRect(125, 30, 3, 100, paint);
        }
        using var matte = SelectionMask.FromRect(256, 160, new(20, 20, 100, 140));
        matte.SetPixel(19, 80, new SKColor(0, 0, 0, 87));
        matte.SetPixel(60, 80, new SKColor(0, 0, 0, 219));
        using var result = BackgroundMatting.Combine(prior, matte, default);
        Assert.Equal(87, result.GetPixel(19, 80).Alpha);
        Assert.Equal(255, result.GetPixel(60, 80).Alpha);
        Assert.Equal(255, result.GetPixel(200, 80).Alpha);
        Assert.Equal(255, result.GetPixel(165, 80).Alpha);
        Assert.Equal(255, result.GetPixel(126, 80).Alpha);
        Assert.Equal(0, prior.GetPixel(19, 80).Alpha);
    }

    [Fact]
    public void Recovery_requires_the_larger_matte_to_contain_the_first_pass()
    {
        using var prior = SelectionMask.FromRect(200, 160, new(30, 60, 60, 90));
        using var matching = SelectionMask.FromRect(200, 160, new(20, 20, 160, 140));
        using var unrelated = SelectionMask.FromRect(200, 160, new(100, 20, 190, 140));
        using var recovered = BackgroundMatting.Combine(prior, matching, default);
        using var protectedMask = BackgroundMatting.Combine(prior, unrelated, default);
        Assert.Equal(255, recovered.GetPixel(130, 80).Alpha);
        Assert.Equal(0, protectedMask.GetPixel(130, 80).Alpha);
        Assert.Equal(255, protectedMask.GetPixel(45, 75).Alpha);
    }

    [Fact]
    public void An_empty_first_pass_can_recover_a_subject_but_not_an_opaque_frame()
    {
        using var empty = Pixels.NewMask(128, 128);
        using var full = Pixels.NewMask(128, 128, 255);
        using var subject = SelectionMask.FromRect(128, 128, new(30, 30, 90, 90));
        using var recovered = BackgroundMatting.Combine(empty, subject, default);
        using var rejected = BackgroundMatting.Combine(empty, full, default);
        Assert.Equal(subject.Bytes, recovered.Bytes);
        Assert.Equal(empty.Bytes, rejected.Bytes);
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
            if (!ModelRunner.CanRun(LocalSelectionModels.Openings) || !TrimapMatting.IsAvailable)
                Skip = "Requires both local BiRefNet models.";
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
