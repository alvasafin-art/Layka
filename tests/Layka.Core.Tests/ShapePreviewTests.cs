using Layka.Editing;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;
using Xunit;

namespace Layka.Core.Tests;

public class ShapePreviewTests
{
    [Theory]
    [InlineData(240, 80, false)]
    [InlineData(80, 240, false)]
    [InlineData(240, 80, true)]
    [InlineData(33, 80, true)]
    public void Live_corners_and_stroke_match_the_commit_without_changing_the_source(int width, int height, bool separate)
    {
        var editor = EditorSession.NewCanvas(300, 300);
        var shape = new ShapeStyle(ShapeKind.RoundedRectangle, (uint)SKColors.Red, 24)
        {
            Stroke = (uint)SKColors.Blue, StrokeWidth = 4,
            Corners = separate ? new CornerRadii(24, 18, 10, 14) : null
        };
        var layer = editor.AddShape(shape, SKRect.Create(20, 20, 80, 80))!;
        var pixels = layer.Pixels;
        var history = editor.History.CurrentId;
        var edit = editor.BeginTransform()!;
        edit.Set(SKRect.Create(20, 20, width, height), 0);
        using var frame = editor.CaptureCanvasRenderFrame()!;
        Assert.Same(pixels, layer.Pixels);
        Assert.Equal(history, editor.History.CurrentId);
        var preview = editor.Composite().Bytes;
        edit.Set(SKRect.Create(20, 20, 140, 140), 0);
        frame.Prepare();
        using var rendered = Pixels.NewColor(300, 300);
        frame.Snapshot.RenderView(rendered, editor.Document.Bounds, RenderView.Identity);
        Assert.True(preview.AsSpan().SequenceEqual(rendered.Bytes));
        edit.Set(SKRect.Create(20, 20, width, height), 0);
        editor.CommitTransform();
        Assert.True(preview.AsSpan().SequenceEqual(editor.Composite().Bytes));
        editor.Undo();
        Assert.Same(pixels, editor.ActiveLayer!.Pixels);
    }

    [Fact]
    public void Free_transform_keeps_the_original_style_across_multiple_previews_and_cancel()
    {
        var editor = EditorSession.NewCanvas(360, 180);
        var layer = editor.AddShape(new(ShapeKind.RoundedRectangle, (uint)SKColors.Green, 24),
            SKRect.Create(140, 50, 80, 80))!;
        var original = editor.Composite().Bytes;
        var history = editor.History.CurrentId;
        editor.BeginFreeTransform();
        editor.SetTransformSize(200, 100);
        editor.SetTransformSize(300, 100);
        var normal = editor.Composite().Bytes;
        editor.FreeTransform!.ScaleStyles = true;
        var scaled = editor.Composite().Bytes;
        Assert.False(normal.AsSpan().SequenceEqual(scaled));
        Assert.Equal(24, layer.Shape!.CornerRadius);
        editor.CancelTransform();
        Assert.Equal(history, editor.History.CurrentId);
        Assert.True(original.AsSpan().SequenceEqual(editor.Composite().Bytes));
    }
}
