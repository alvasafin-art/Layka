using Layka.Editing;
using Layka.Rendering;
using Layka.Selections;
using Layka.Vision;
using SkiaSharp;

namespace Layka.Core.Tests;

public class LocalObjectSelectionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Overlapping_predictions_prefer_the_complete_crop_and_dispose_both_inputs(bool clipped)
    {
        using var source = Pixels.NewColor(600, 450);
        SKBitmap? full = null, local = null;
        SKBitmap Predict(SKBitmap image, SKPointI? point, SKRectI? box, CancellationToken token)
        {
            if (image == source)
                return full = SelectionMask.FromRect(600, 450, new(50, 20, 500, 350));
            return local = clipped ? SelectionMask.All(image.Width, image.Height)
                : SelectionMask.FromRect(image.Width, image.Height, new(94, 95, 107, 105));
        }
        using var result = LocalObjectSelection.FindInstance(source, new(400, 180), Predict, default, out var area, overlap: true);
        Assert.NotNull(result);
        Assert.NotNull(local);
        Assert.NotNull(full);
        Assert.Equal(IntPtr.Zero, local.Handle);
        Assert.Equal(IntPtr.Zero, full.Handle);
        using var placed = PromptSegmentation.Place(result, area, source.Info.Rect);
        Assert.Equal(clipped ? new SKRectI(50, 20, 500, 350) : new SKRectI(394, 175, 407, 185), SelectionMask.Bounds(placed));
    }

    [Fact]
    public void Unused_full_frame_failure_does_not_override_a_valid_detail()
    {
        using var source = Pixels.NewColor(600, 450);
        SKBitmap Predict(SKBitmap image, SKPointI? point, SKRectI? box, CancellationToken token) =>
            image == source ? throw new InvalidOperationException("Unused fallback")
                : SelectionMask.FromRect(image.Width, image.Height, new(90, 90, 110, 110));
        using var result = LocalObjectSelection.FindInstance(source, new(400, 180), Predict, default, out _, overlap: true);
        Assert.NotNull(result);
        Assert.Equal(255, result.GetPixel(100, 100).Alpha);
    }

    [Fact]
    public void Edge_cache_requires_identical_pixels_silhouette_and_profile_and_never_lends_its_mask()
    {
        var cache = new ObjectEdgeCache();
        using var source = Pixels.NewColor(120, 80);
        source.Erase(SKColors.Gray);
        using var crop = Pixels.Subset(source, new(10, 5, 110, 75));
        using var prior = SelectionMask.FromRect(100, 70, new(10, 10, 80, 60));
        var calls = 0;
        SKBitmap Run(SKBitmap image, ObjectSelectionProfile profile = ObjectSelectionProfile.Normal, CancellationToken token = default) =>
            cache.GetOrCompute(image, prior, profile, () => Pixels.NewMask(100, 70, (byte)++calls), token);

        using (var first = Run(crop)) first.Erase(SKColors.White);
        using var copy = Pixels.Clone(crop);
        using (var same = Run(copy)) Assert.Equal(1, same.GetPixel(0, 0).Alpha);
        Assert.Throws<OperationCanceledException>(() => Run(copy, token: new CancellationToken(true)));
        copy.SetPixel(99, 69, SKColors.Orange);
        using (var edited = Run(copy)) Assert.Equal(2, edited.GetPixel(0, 0).Alpha);
        prior.SetPixel(2, 2, SKColors.White);
        using (var changed = Run(copy)) Assert.Equal(3, changed.GetPixel(0, 0).Alpha);
        using (var fur = Run(copy, ObjectSelectionProfile.HairAndFur)) Assert.Equal(4, fur.GetPixel(0, 0).Alpha);
        cache.Clear();
        using (var cleared = Run(copy, ObjectSelectionProfile.HairAndFur)) Assert.Equal(5, cleared.GetPixel(0, 0).Alpha);
    }

    [Fact]
    public void Occluded_part_is_recovered_whole_without_filling_the_gap_or_chaining_to_neighbours()
    {
        using var mask = Pixels.NewMask(120, 100);
        using (var canvas = new SKCanvas(mask))
        using (var paint = new SKPaint { Color = SKColors.White })
        {
            canvas.DrawRect(10, 10, 55, 18, paint);
            canvas.DrawRect(10, 20, 15, 70, paint);
            canvas.DrawRect(52, 50, 26, 50, paint);
            canvas.DrawRect(70, 30, 35, 10, paint);
        }
        var before = mask.Bytes;
        using var instance = ObjectSelection.PromptedInstance(mask, new(12, 15), default);
        Assert.NotNull(instance);
        Assert.Equal(255, instance.GetPixel(77, 99).Alpha);
        Assert.Equal(0, instance.GetPixel(40, 65).Alpha);
        Assert.Equal(0, instance.GetPixel(73, 35).Alpha);
        Assert.Equal(before, mask.Bytes);
    }

    [Theory]
    [InlineData(430, 300)]
    [InlineData(6, 180)]
    public void Small_target_uses_the_local_grid_and_returns_to_the_clicked_document_pixel(int x, int y)
    {
        using var source = Pixels.NewColor(600, 450);
        var calls = 0;
        SKBitmap Predict(SKBitmap image, SKPointI? point, SKRectI? box, CancellationToken token)
        {
            calls++;
            Assert.Null(box);
            Assert.True(image.Width < source.Width);
            var p = point!.Value;
            return SelectionMask.FromRect(image.Width, image.Height, new(p.X - 6, p.Y - 4, p.X + 7, p.Y + 5));
        }
        using var result = LocalObjectSelection.FindInstance(source, new(x, y), Predict, default, out var area);
        Assert.NotNull(result);
        using var placed = PromptSegmentation.Place(result, area, source.Info.Rect);
        Assert.Equal(new SKRectI(x - 6, y - 4, x + 7, y + 5), SelectionMask.Bounds(placed));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Clipped_or_missed_local_prediction_retries_once_and_never_accepts_an_unrelated_mask(bool clipped, bool found)
    {
        using var source = Pixels.NewColor(600, 450);
        var click = new SKPointI(400, 180);
        var calls = 0;
        SKBitmap Predict(SKBitmap image, SKPointI? point, SKRectI? box, CancellationToken token)
        {
            calls++;
            if (calls == 1 && clipped) return SelectionMask.All(image.Width, image.Height);
            if (calls == 2 && found)
            {
                Assert.Equal(click, point);
                return SelectionMask.FromRect(image.Width, image.Height, new(50, 20, 500, 350));
            }
            return SelectionMask.FromRect(image.Width, image.Height, new(10, 10, 40, 40));
        }
        using var result = LocalObjectSelection.FindInstance(source, click, Predict, default, out var area);
        Assert.Equal(2, calls);
        Assert.Equal(source.Info.Rect, area);
        if (found) Assert.Equal(255, result!.GetPixel(click.X, click.Y).Alpha);
        else Assert.Null(result);
    }

    [Fact]
    public void A_conflict_on_one_side_does_not_disable_valid_edge_coverage_elsewhere()
    {
        using var image = Pixels.NewColor(120, 90);
        image.Erase(SKColors.Gray);
        using var prior = SelectionMask.FromRect(120, 90, new(25, 15, 95, 75));
        using var proposal = Pixels.Clone(prior);
        using (var draw = new SKCanvas(proposal))
        using (var paint = new SKPaint { Color = SKColors.White })
            draw.DrawRect(95, 35, 20, 20, paint);
        proposal.SetPixel(24, 45, new SKColor(0, 0, 0, 103));
        var before = prior.Bytes;
        using var result = ObjectEdgeRefinement.Constrain(image, prior, proposal, 5, default);
        Assert.Equal(103, result.GetPixel(24, 45).Alpha);
        Assert.True(result.GetPixel(98, 45).Alpha < 16);
        Assert.Equal(0, result.GetPixel(103, 45).Alpha);
        Assert.Equal(255, result.GetPixel(84, 45).Alpha);
        Assert.Equal(before, prior.Bytes);
    }

    [Fact]
    public async Task Transparent_click_does_not_replace_the_existing_selection_or_add_history()
    {
        var session = EditorSession.NewCanvas(80, 80);
        session.AddBlankLayer();
        session.SampleAllLayers = false;
        session.SelectRect(new(4, 4, 20, 15));
        var initial = session.Selection;
        var state = session.History.CurrentId;
        Assert.False(await session.SelectLocalObjectAsync(new(40, 40), null, ObjectSelectionProfile.Normal, SelectionMode.Replace));
        Assert.Same(initial, session.Selection);
        Assert.Equal(state, session.History.CurrentId);
    }
}
