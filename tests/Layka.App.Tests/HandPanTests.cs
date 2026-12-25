using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Layka.Editing;
using Layka.Model;
using Layka.Rendering;
using Layka.Selections;
using SkiaSharp;

namespace Layka.App.Tests;

public sealed class HandPanTests
{
    private const RawInputModifiers Left = RawInputModifiers.LeftMouseButton;
    private readonly MainWindow window = new() { Width = 1280, Height = 820 };
    private readonly EditorSession editor = EditorSession.NewCanvas(600, 400, SKColors.White);

    private void Start(Tool tool)
    {
        window.Show();
        window.AddSession(editor);
        window.SelectTool(tool);
        editor.View = editor.View with { Snap = false };
        window.Canvas.ZoomTo(1);
        Dispatcher.UIThread.RunJobs();
        Screenshots.WaitForCanvas(window);
    }

    private void Close()
    {
        editor.MarkEmbeddedSaved();
        window.Close();
    }

    private Point At(int x, int y) => window.Canvas.TranslatePoint(window.Canvas.ToScreen(new(x, y)), window)!.Value;

    private void Click(int x, int y)
    {
        var point = At(x, y);
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private SKBitmap Sample(int x, int y, int width, int height)
    {
        Screenshots.WaitForCanvas(window);
        var point = At(x, y);
        using var frame = window.CaptureRenderedFrame()!;
        var bitmap = Pixels.NewColor(width, height);
        frame.CopyPixels(new((int)point.X, (int)point.Y, width, height), bitmap.GetPixels(), bitmap.ByteCount, bitmap.RowBytes);
        return bitmap;
    }

    private void AssertLiveLine()
    {
        using var strip = Sample(196, 120, 9, 60);
        Assert.Contains(Enumerable.Range(0, 60), y =>
            Enumerable.Range(0, 9).Any(x => strip.GetPixel(x, y).Red < 60));
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Polygon_preview_survives_pan_and_capture_loss(bool middle, bool loseCapture)
    {
        try
        {
            editor.LassoKind = LassoKind.Polygonal;
            Start(Tool.Lasso);
            IPointer? pointer = null;
            window.Canvas.PointerPressed += (_, e) => pointer = e.Pointer;
            Click(100, 100);
            Click(200, 100);
            var start = At(200, 220);
            var end = start + new Vector(36, 28);
            window.MouseMove(start);
            AssertLiveLine();
            var button = middle ? MouseButton.Middle : MouseButton.Left;
            if (!middle) window.KeyPressQwerty(PhysicalKey.Space, 0);
            window.MouseDown(start, button);
            window.MouseMove(end, middle ? RawInputModifiers.MiddleMouseButton : Left);
            Assert.Equal(end, At(200, 220));
            AssertLiveLine();
            if (loseCapture) pointer!.Capture(null);
            window.MouseUp(end, button);
            if (!middle) window.KeyReleaseQwerty(PhysicalKey.Space, 0);
            window.MouseMove(At(200, 240));
            AssertLiveLine();
            Click(200, 240);
            window.KeyPressQwerty(PhysicalKey.Enter, 0);
            Assert.Equal(new SKRectI(100, 100, 200, 240), SelectionMask.Bounds(editor.Selection!));
        }
        finally { Close(); }
    }

    [AvaloniaTheory]
    [InlineData(Tool.Brush, false)]
    [InlineData(Tool.Brush, true)]
    [InlineData(Tool.Marquee, false)]
    [InlineData(Tool.Marquee, true)]
    [InlineData(Tool.Shape, false)]
    [InlineData(Tool.Shape, true)]
    [InlineData(Tool.Lasso, false)]
    [InlineData(Tool.Lasso, true)]
    public void Space_suspends_a_captured_edit_and_excludes_pan_from_the_result(Tool tool, bool releaseWhilePanning)
    {
        try
        {
            editor.LassoKind = LassoKind.Freehand;
            editor.ShapeKind = ShapeKind.Rectangle;
            Start(tool);
            editor.Foreground = SKColors.Black;
            var history = editor.History.CurrentId;
            var start = At(100, 100);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(At(200, 100), Left);
            window.MouseMove(At(200, 200), Left);
            var end = At(280, 260);
            window.KeyPressQwerty(PhysicalKey.Space, 0);
            window.MouseMove(end, Left);
            Assert.Equal(end, At(200, 200));
            Assert.True(window.Canvas.IsDragging);
            Assert.Equal(history, editor.History.CurrentId);
            if (!releaseWhilePanning)
            {
                window.KeyReleaseQwerty(PhysicalKey.Space, 0);
                end = At(240, 220);
                window.MouseMove(end, Left);
            }
            window.MouseUp(end, MouseButton.Left);
            if (releaseWhilePanning) window.KeyReleaseQwerty(PhysicalKey.Space, 0);
            var right = releaseWhilePanning ? 200 : 240;
            var bottom = releaseWhilePanning ? 200 : 220;
            Assert.False(window.Canvas.IsDragging);
            if (tool == Tool.Brush)
            {
                var image = editor.Composite();
                Assert.Equal(SKColors.White, image.GetPixel(270, 252));
                Assert.Equal(SKColors.Black, image.GetPixel(right - 1, bottom - 1));
            }
            else if (tool == Tool.Shape)
                Assert.Equal(new SKRect(100, 100, right, bottom), editor.ActiveLayer!.ControlBounds);
            else
                Assert.Equal(new SKRectI(100, 100, right, bottom), SelectionMask.Bounds(editor.Selection!));
            editor.Undo();
            Assert.Equal(history, editor.History.CurrentId);
        }
        finally { Close(); }
    }

    [AvaloniaFact]
    public void Moving_the_hand_past_the_canvas_limit_does_not_extend_a_shape_on_release()
    {
        try
        {
            editor.ShapeKind = ShapeKind.Rectangle;
            Start(Tool.Shape);
            window.MouseDown(At(100, 100), MouseButton.Left);
            window.MouseMove(At(250, 210), Left);
            window.KeyPressQwerty(PhysicalKey.Space, 0);
            var far = At(250, 210) + new Vector(1100, 0);
            window.MouseMove(far, Left);
            Assert.NotEqual(far, At(250, 210));
            window.MouseUp(far, MouseButton.Left);
            window.KeyReleaseQwerty(PhysicalKey.Space, 0);
            Assert.Equal(new SKRect(100, 100, 250, 210), editor.ActiveLayer!.ControlBounds);
        }
        finally { Close(); }
    }

    [AvaloniaTheory]
    [InlineData(Tool.Gradient)]
    [InlineData(Tool.Crop)]
    [InlineData(Tool.Move)]
    [InlineData(Tool.Artboard)]
    [InlineData(Tool.SelectionBrush)]
    [InlineData(Tool.Eraser)]
    public void Panning_keeps_tool_geometry_and_painted_pixels_fixed(Tool tool)
    {
        try
        {
            if (tool == Tool.Artboard) editor.ConvertToArtboards("Board");
            if (tool == Tool.Move) editor.AddShape(new(ShapeKind.Rectangle, 0xffaabbcc, 0), SKRect.Create(70, 70, 110, 90));
            Start(tool);
            window.MouseMove(At(120, 120));
            window.MouseDown(At(120, 120), MouseButton.Left);
            window.MouseMove(At(180, 140), Left);
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.Canvas.IsDragging);
            var before = editor.Composite().Bytes;
            var crop = window.Canvas.CropRect;
            var board = window.Canvas.ArtboardPreviewOffset;
            var history = editor.History.CurrentId;
            var end = At(240, 215);
            window.KeyPressQwerty(PhysicalKey.Space, 0);
            window.MouseMove(end, Left);
            Assert.Equal(end, At(180, 140));
            Assert.Equal(crop, window.Canvas.CropRect);
            Assert.Equal(board, window.Canvas.ArtboardPreviewOffset);
            Assert.True(before.AsSpan().SequenceEqual(editor.Composite().Bytes));
            Assert.Equal(history, editor.History.CurrentId);
            window.KeyReleaseQwerty(PhysicalKey.Space, 0);
            window.MouseUp(end, MouseButton.Left);
            Assert.False(window.Canvas.IsDragging);
            if (tool == Tool.Move) Assert.Equal(new SKRect(130, 90, 240, 180), editor.ActiveLayer!.ControlBounds);
            if (tool == Tool.Artboard) Assert.Equal(SKRectI.Create(60, 20, 600, 400), editor.ActiveArtboard!.Bounds);
            if (tool == Tool.SelectionBrush) Assert.True(SelectionMask.Bounds(editor.Selection!).Right < 240);
        }
        finally { Close(); }
    }

    [AvaloniaFact]
    public void Rounded_rectangle_preview_matches_the_committed_corner_even_after_panning()
    {
        try
        {
            var layer = editor.AddShape(new(ShapeKind.RoundedRectangle, 0xff5378e8, 40),
                SKRect.Create(100, 100, 140, 140))!;
            Start(Tool.Move);
            window.Canvas.ShowTransformControls = true;
            window.Canvas.ConstrainObjectSize = false;
            window.MouseDown(At(240, 170), MouseButton.Left);
            window.MouseMove(At(500, 170), Left);
            Assert.Equal(400, layer.Transform.Width);
            Assert.Equal(140, layer.Transform.Height);
            window.KeyPressQwerty(PhysicalKey.Space, 0);
            window.MouseMove(At(520, 190), Left);
            window.KeyReleaseQwerty(PhysicalKey.Space, 0);
            Assert.Equal(400, layer.Transform.Width);
            // The radius handle returns at (136, 136) on release. Compare the curved edge only.
            using var preview = Sample(108, 108, 20, 20);
            Assert.NotEqual(preview.GetPixel(0, 0), preview.GetPixel(19, 19));
            Assert.True(Screenshots.Save(window, "rounded-rectangle-resizing"));
            window.MouseUp(At(500, 170), MouseButton.Left);
            using var committed = Sample(108, 108, 20, 20);
            Assert.Equal(400, layer.Pixels!.Width);
            Assert.True(Screenshots.Save(window, "rounded-rectangle-committed"));
            Assert.True(preview.Bytes.AsSpan().SequenceEqual(committed.Bytes));
        }
        finally { Close(); }
    }
}
