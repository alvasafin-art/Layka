using Layka.Editing;
using Layka.Rendering;
using Layka.Selections;
using Layka.Vision;
using SkiaSharp;

namespace Layka.Core.Tests;

public class LocalObjectSelectionTests
{
    [Theory]
    [InlineData(.9f, .9f, .2f, 0)]
    [InlineData(.1f, .9f, .2f, 1)]
    [InlineData(.1f, .2f, .9f, 2)]
    public void MobileSam_uses_only_the_highest_predicted_IoU(float a, float b, float c, int expected)
    {
        const int area = 256 * 256;
        var masks = new float[3 * area];
        for (int i = 0; i < 3; i++) masks[i * area] = i;
        var result = PromptSegmentation.SelectMobileMask(new(masks, [1, 3, 256, 256]), new([a, b, c], [1, 3]));
        Assert.Equal(area, result.Length);
        Assert.Equal((float)expected, result[0]);
    }

    [Fact]
    public void MobileSam_rejects_nonfinite_or_single_predictions()
    {
        ModelRunner.Output masks = new(new float[3 * 256 * 256], [1, 3, 256, 256]);
        Assert.Throws<InvalidDataException>(() => PromptSegmentation.SelectMobileMask(masks, new([1, float.NaN, 0], [1, 3])));
        Assert.Throws<InvalidDataException>(() => PromptSegmentation.SelectMobileMask(masks, new([1], [1, 1])));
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
