using Layka.Editing;
using Layka.Model;
using SkiaSharp;
using Xunit;

namespace Layka.Core.Tests;

public class ArtboardSelectionTests
{
    private static EditorSession Project()
    {
        var editor = EditorSession.NewCanvas(40, 20, SKColors.Coral);
        editor.ConvertToArtboards("A", -80, -30);
        editor.AddArtboard("B", SKRectI.Create(0, 10, 20, 40));
        editor.AddArtboard("C", SKRectI.Create(111, 81, 30, 30));
        editor.FocusArtboard(editor.Artboards[0].Id);
        return editor;
    }

    [Fact]
    public void Toggling_members_does_not_edit_content_or_leave_hidden_targets()
    {
        var editor = Project();
        var ids = editor.Artboards.Select(b => b.Id).ToArray();
        var history = editor.History.CurrentId;
        editor.FocusArtboard(ids[2], extend: true);
        editor.FocusArtboard(ids[1], extend: true);
        Assert.Equal(ids[0], editor.ActiveArtboard!.Id);
        editor.FocusArtboard(ids[0], extend: true);
        Assert.Equal(ids.Skip(1), editor.SelectedArtboards.Select(b => b.Id));
        editor.FocusArtboard(ids[2], extend: true);
        Assert.Equal(ids[1], Assert.Single(editor.SelectedArtboards).Id);
        editor.FocusArtboard(ids[0], extend: true);
        editor.HideOtherArtboards = true;
        Assert.False(editor.HasMultipleArtboardsSelected);
        editor.HideOtherArtboards = false;
        Assert.Single(editor.SelectedArtboards);
        editor.FocusArtboard(ids[0]);
        editor.FocusArtboard(ids[1], extend: true);
        editor.SelectLayer(editor.Document.Layers[0].Id);
        Assert.Empty(editor.SelectedArtboards);
        editor.ClearLayerSelection();
        Assert.Single(editor.SelectedArtboards);
        editor.FocusArtboard(ids[1], extend: true);
        editor.EditRgbChannels(RgbChannels.Red);
        Assert.Empty(editor.SelectedArtboards);
        editor.EditRgbChannels();
        Assert.Single(editor.SelectedArtboards);
        Assert.Equal(history, editor.History.CurrentId);
    }

    [Theory]
    [InlineData(ObjectAlignment.Left, -80, -30, -80, 10)]
    [InlineData(ObjectAlignment.Center, -50, -30, -40, 10)]
    [InlineData(ObjectAlignment.Right, -20, -30, 0, 10)]
    [InlineData(ObjectAlignment.Top, -80, -30, 0, -30)]
    [InlineData(ObjectAlignment.Middle, -80, 0, 0, -10)]
    [InlineData(ObjectAlignment.Bottom, -80, 30, 0, 10)]
    public void Alignment_uses_only_selected_bounds_and_one_undo(ObjectAlignment alignment, int ax, int ay, int bx, int by)
    {
        var editor = Project();
        editor.FocusArtboard(editor.Artboards[1].Id, true);
        var before = editor.Artboards.ToArray();
        var history = editor.History.CurrentId;
        editor.AlignArtboards(alignment);
        Assert.Equal(SKRectI.Create(ax, ay, 40, 20), editor.ActiveArtboard!.Bounds);
        Assert.Equal(SKRectI.Create(bx, by, 20, 40), editor.Artboards[1].Bounds);
        Assert.Same(before[2], editor.Artboards[2]);
        Assert.Same(before[0].Contents, editor.Document);
        Assert.Same(before[1].Contents, editor.Artboards[1].Contents);
        var after = editor.History.CurrentId;
        Assert.NotEqual(history, after);
        editor.AlignArtboards(alignment);
        Assert.Equal(after, editor.History.CurrentId);
        editor.Undo();
        Assert.Equal(history, editor.History.CurrentId);
        Assert.Equal(before.Select(b => b.Bounds), editor.Artboards.Select(b => b.Bounds));
        editor.Redo();
        Assert.Equal(after, editor.History.CurrentId);
        Assert.Equal(2, editor.SelectedArtboardCount);
        Assert.Equal(SKColors.Coral, editor.Composite().GetPixel(10, 10));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Automatic_spacing_preserves_endpoints_and_manual_spacing_anchors_the_first(bool horizontal)
    {
        var editor = Project();
        var history = editor.History.CurrentId;
        editor.FocusArtboard(editor.Artboards[2].Id, true);
        editor.DistributeArtboardGaps(horizontal);
        Assert.Equal(history, editor.History.CurrentId);
        editor.FocusArtboard(editor.Artboards[1].Id, true);
        var original = editor.Artboards.ToArray();
        editor.DistributeArtboardGaps(horizontal);
        var boards = editor.Artboards;
        int Gap(int i) => horizontal ? boards[i].X - boards[i - 1].Bounds.Right : boards[i].Y - boards[i - 1].Bounds.Bottom;
        Assert.InRange(Math.Abs(Gap(1) - Gap(2)), 0, 1);
        Assert.Same(original[0], boards[0]);
        Assert.Same(original[2], boards[2]);
        editor.DistributeArtboardGaps(horizontal, 17);
        Assert.Equal(17, Gap(1));
        Assert.Equal(17, Gap(2));
        Assert.Same(original[0], boards[0]);
    }

    [Fact]
    public void Duplicate_copies_only_selected_artboards_and_remaps_layers_in_one_step()
    {
        var editor = Project();
        var originals = editor.Artboards.ToArray();
        editor.FocusArtboard(originals[2].Id, true);
        var names = editor.SelectedArtboards.ToDictionary(b => b.Id, b => b.Name + " copy");
        var history = editor.History.CurrentId;
        editor.DuplicateArtboards(originals[2].Id, 11, 181, names);
        Assert.Equal(5, editor.Artboards.Count);
        var copies = editor.SelectedArtboards.ToArray();
        Assert.Equal(new[] { "A copy", "C copy" }, copies.Select(b => b.Name));
        Assert.Equal(SKRectI.Create(-180, 70, 40, 20), copies[0].Bounds);
        Assert.Equal(SKRectI.Create(11, 181, 30, 30), copies[1].Bounds);
        Assert.Same(editor.ActiveArtboard, copies[1]);
        Assert.NotEqual(originals[0].Contents.Layers[0].Id, copies[0].Contents.Layers[0].Id);
        Assert.Same(originals[0].Contents.Layers[0].Pixels, copies[0].Contents.Layers[0].Pixels);
        Assert.Equal(5, editor.Artboards.Select(b => b.Id).Distinct().Count());
        editor.Undo();
        Assert.Equal(history, editor.History.CurrentId);
        Assert.Equal(originals.Select(b => b.Id), editor.Artboards.Select(b => b.Id));
        editor.Redo();
        Assert.Equal(copies.Select(b => b.Id), editor.Artboards.Skip(3).Select(b => b.Id));
    }

    [Fact]
    public void Invalid_group_copy_is_rejected_before_any_board_or_history_changes()
    {
        var editor = Project();
        var first = editor.ActiveArtboard!;
        editor.FocusArtboard(editor.Artboards[2].Id, true);
        var names = editor.SelectedArtboards.ToDictionary(b => b.Id, b => b.Name);
        var history = editor.History.CurrentId;
        Assert.Throws<ArgumentException>(() => editor.DuplicateArtboards(first.Id, Artboard.MaxPosition, 0, names));
        Assert.Equal(3, editor.Artboards.Count);
        Assert.Equal(2, editor.SelectedArtboardCount);
        Assert.Equal(history, editor.History.CurrentId);
        Assert.False(editor.IsInteracting);
    }

    [Fact]
    public void Movement_is_atomic_even_when_only_a_neighbour_would_overflow()
    {
        var editor = Project();
        editor.FocusArtboard(editor.Artboards[2].Id, true);
        var history = editor.History.CurrentId;
        editor.MoveSelectedArtboards(Artboard.MaxPosition, 0);
        Assert.Equal(history, editor.History.CurrentId);
        Assert.Equal(-80, editor.ActiveArtboard!.X);
        editor.MoveSelectedArtboards(20, -7);
        Assert.Equal(new[] { -60, 0, 131 }, editor.Artboards.Select(b => b.X));
        Assert.Equal(new[] { -37, 10, 74 }, editor.Artboards.Select(b => b.Y));
        editor.Undo();
        Assert.Equal(history, editor.History.CurrentId);
    }
}
