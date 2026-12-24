using Layka.Editing;
using Layka.Model;
using SkiaSharp;

namespace Layka.Core.Tests;

public class ArtboardSnapTests
{
    private static Artboard Board(int x, int y, int w = 100, int h = 80) =>
        new(Guid.NewGuid(), "Board", x, y, new Document(w, h));

    [Fact]
    public void Only_a_copy_can_snap_to_the_source_and_shift_preserves_the_locked_axis()
    {
        var source = Board(-200, -100);
        var near = new SKPointI(-103, -96);
        var move = new ArtboardSnapIndex([source, Board(-103, -96) with { IsPasteboard = true }], source, false);
        var free = move.Move(near, 6, null);
        Assert.Equal(near, free.Position);
        Assert.Null(free.X);
        Assert.Null(free.Y);
        var copy = new ArtboardSnapIndex([source], source, true);
        var snap = copy.Move(near, 6, null);
        Assert.Equal(new SKPointI(-100, -100), snap.Position);
        Assert.Equal(-100f, snap.X);
        Assert.Equal(-100f, snap.Y);
        Assert.Equal(new SKPointI(-100, -96), copy.Move(near, 6, true).Position);
        Assert.Equal(near, copy.Move(near, 2, null).Position);
    }

    [Fact]
    public void Different_sizes_can_share_centers_or_trailing_edges()
    {
        var source = Board(0, 0);
        var index = new ArtboardSnapIndex([Board(200, 100, 160, 120)], source, false);
        var middle = index.Move(new(232, 119), 6, null);
        Assert.Equal(new SKPointI(230, 120), middle.Position);
        Assert.Equal(280f, middle.X);
        Assert.Equal(160f, middle.Y);
        Assert.Equal(new SKPointI(260, 140), index.Move(new(257, 145), 6, null).Position);
    }

    [Theory]
    [InlineData(true, 0, 280, 143, 140)]
    [InlineData(true, 0, 140, 276, 280)]
    [InlineData(false, 0, 120, -118, -120)]
    [InlineData(false, 0, 240, 118, 120)]
    public void Equal_gaps_between_or_beyond_neighbors(bool row, int first, int second, int near, int expected)
    {
        Artboard At(int p) => row ? Board(p, 10) : Board(10, p);
        var source = At(400);
        var index = new ArtboardSnapIndex([At(first), At(second), source], source, false);
        var result = index.Move(new(At(near).X, At(near).Y), 6, row);
        Assert.Equal(expected, row ? result.Position.X : result.Position.Y);
        Assert.Equal(2, result.Gaps.Length);
        Assert.All(result.Gaps, gap => Assert.Equal(40, SKPoint.Distance(gap.From, gap.To)));
    }

    [Fact]
    public void Uneven_pixel_remainder_does_not_show_false_equal_gaps()
    {
        var index = new ArtboardSnapIndex([Board(0, 0), Board(281, 0)], Board(500, 0), false);
        var result = index.Move(new(139, 0), 6, null);
        Assert.Equal(139, result.Position.X);
        Assert.Empty(result.Gaps);
    }
}
