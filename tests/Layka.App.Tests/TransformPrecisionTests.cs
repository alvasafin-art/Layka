using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.Editing;
using Layka.Model;
using Layka.Rendering;
using Layka.Selections;
using SkiaSharp;
using static Layka.App.Tests.StudioAcceptanceMatrixTests;

namespace Layka.App.Tests;

public class TransformPrecisionTests
{
    private const RawInputModifiers Shift = RawInputModifiers.Shift;
    private const RawInputModifiers Left = RawInputModifiers.LeftMouseButton;

    private static void Run(Action<MainWindow, EditorSession, Layer, Layer, Func<int, int, Point>> test, int size = 100)
    {
        var w = new MainWindow { Width = 1280, Height = 840 };
        var s = EditorSession.NewCanvas(800, 600, SKColors.White);
        Layer Box(int x)
        {
            var pixels = Pixels.NewColor(size, size);
            pixels.Erase(SKColors.Coral);
            var layer = Layer.Raster($"Box {x}", pixels, x, 200);
            s.Document.Layers.Add(layer);
            return layer;
        }
        var a = Box(200);
        var b = Box(500);
        try
        {
            w.Show();
            w.AddSession(s);
            w.SelectTool(Tool.Move);
            s.SelectLayer(a.Id);
            s.View = s.View with { Snap = false };
            w.Canvas.AutoSelect = w.Canvas.ShowTransformControls = true;
            w.Canvas.ZoomTo(1);
            Pump(w);
            test(w, s, a, b, (x, y) => w.Canvas.TranslatePoint(w.Canvas.ToScreen(new(x, y)), w)!.Value);
        }
        finally { Close(w); }
    }

    [AvaloniaFact]
    public void Shift_after_press_keeps_both_layers_and_holds_the_axis_until_released() => Run((w, s, a, b, at) =>
    {
        s.SelectLayer(b.Id, extend: true);
        Pump(w);
        w.MouseDown(at(250, 250), MouseButton.Left);
        w.MouseMove(at(290, 260), Left);
        w.KeyPressQwerty(PhysicalKey.ShiftLeft, 0);
        w.MouseMove(at(290, 291), Left | Shift);
        Assert.Equal((240d, 200d, 540d, 200d), (a.Transform.X, a.Transform.Y, b.Transform.X, b.Transform.Y));
        w.KeyReleaseQwerty(PhysicalKey.ShiftLeft, Shift);
        Assert.Equal(241, a.Transform.Y);
        w.KeyPressQwerty(PhysicalKey.ShiftLeft, 0);
        w.MouseUp(at(320, 291), MouseButton.Left, Shift);
        Assert.Equal((200d, 241d, 500d, 241d), (a.Transform.X, a.Transform.Y, b.Transform.X, b.Transform.Y));
        s.Undo();
        Assert.Equal(200, s.Document.Find(b.Id)!.Transform.Y);
    });

    [AvaloniaFact]
    public void Shift_before_press_still_toggles_the_layer_under_the_pointer() => Run((w, s, a, b, at) =>
    {
        s.SelectLayer(b.Id, extend: true);
        Pump(w);
        w.MouseDown(at(250, 250), MouseButton.Left, Shift);
        Assert.Equal(b.Id, Assert.Single(s.Document.SelectedLayerIds));
        w.MouseUp(at(290, 260), MouseButton.Left, Shift);
        Assert.Equal(200, a.Transform.X);
        Assert.Equal(540, b.Transform.X);
    });

    [AvaloniaTheory]
    [InlineData(.25)]
    [InlineData(1)]
    [InlineData(2)]
    public void Tiny_center_moves_without_scaling(double zoom) => Run((w, s, a, _, at) =>
    {
        w.Canvas.ZoomTo(zoom);
        Pump(w);
        w.MouseDown(at(203, 203), MouseButton.Left);
        w.MouseMove(at(235, 215), Left);
        w.MouseUp(at(235, 215), MouseButton.Left);
        Assert.Equal("Move", s.History.UndoName);
        Assert.Equal((232d, 212d, 6d, 6d), (a.Transform.X, a.Transform.Y, a.Transform.Width, a.Transform.Height));
    }, size: 6);

    [AvaloniaFact]
    public void A_group_snaps_only_on_the_axis_chosen_before_crossing_the_diagonal() => Run((w, s, a, b, at) =>
    {
        s.SelectLayer(b.Id, extend: true);
        s.GroupSelectedLayers();
        w.Canvas.AutoSelect = false;
        s.AddGuide(GuideAxis.Vertical, 242);
        s.AddGuide(GuideAxis.Horizontal, 203);
        s.View = s.View with { Snap = true, ShowGuides = true, SnapToGuides = true };
        Pump(w);
        w.MouseDown(at(250, 250), MouseButton.Left);
        w.MouseMove(at(290, 260), Left | Shift);
        w.MouseUp(at(290, 320), MouseButton.Left, Shift);
        Assert.Equal((242d, 200d, 542d, 200d), (a.Transform.X, a.Transform.Y, b.Transform.X, b.Transform.Y));
    });

    [AvaloniaFact]
    public void An_independent_mask_holds_its_vertical_axis_without_moving_the_layer() => Run((w, s, a, _, at) =>
    {
        s.AddMask(a);
        a.MaskLinked = false;
        var start = a.MaskMatrix.MapPoint(0, 0);
        var layer = a.Transform;
        Pump(w);
        w.MouseDown(at(250, 250), MouseButton.Left);
        w.MouseMove(at(256, 280), Left | Shift);
        w.MouseUp(at(310, 280), MouseButton.Left, Shift);
        Assert.Equal(start + new SKPoint(0, 30), a.MaskMatrix.MapPoint(0, 0));
        Assert.Equal(layer, a.Transform);
        s.Undo();
        Assert.Equal(start, s.Document.Find(a.Id)!.MaskMatrix.MapPoint(0, 0));
    });

    [AvaloniaFact]
    public void Grip_preserves_pointer_offset_and_escape_restores_start() => Run((w, s, a, _, at) =>
    {
        var initial = a.Transform;
        w.MouseDown(at(295, 250), MouseButton.Left);
        w.MouseMove(at(305, 250), Left);
        Assert.Equal(110, a.Transform.Width, 6);
        w.KeyPressQwerty(PhysicalKey.Escape, 0);
        w.MouseUp(at(305, 250), MouseButton.Left);
        Assert.Equal(initial, s.Document.Find(a.Id)!.Transform);
        Assert.Null(s.Transform);
    });

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Selection_and_pixels_react_to_stationary_shift(bool outline) => Run((w, s, _, _, at) =>
    {
        if (outline) w.SelectTool(Tool.Marquee);
        s.SelectRect(new SKRect(215, 215, 280, 280));
        Pump(w);
        w.MouseDown(at(250, 250), MouseButton.Left);
        w.MouseMove(at(290, 260), Left);
        Dispatcher.UIThread.RunJobs();
        w.KeyPressQwerty(PhysicalKey.ShiftLeft, 0);
        w.MouseUp(at(290, 260), MouseButton.Left, Shift);
        Assert.Equal(SKRectI.Create(255, 215, 65, 65), SelectionMask.Bounds(s.Selection!));
    });

    [AvaloniaFact]
    public void Releasing_shift_on_mouse_up_restores_free_move_and_cancel_does_not_leave_a_copy() => Run((w, s, a, _, at) =>
    {
        w.MouseDown(at(250, 250), MouseButton.Left);
        w.MouseMove(at(290, 260), Left | Shift);
        Assert.Equal(200, a.Transform.Y);
        w.MouseUp(at(290, 260), MouseButton.Left);
        Assert.Equal((240d, 210d), (a.Transform.X, a.Transform.Y));
        var history = s.History.CurrentId;
        var count = s.Document.Layers.Count;
        w.MouseDown(at(290, 260), MouseButton.Left, RawInputModifiers.Alt);
        w.MouseMove(at(293, 298), Left | RawInputModifiers.Alt | Shift);
        Assert.Equal(count + 1, s.Document.Layers.Count);
        Assert.Equal((240d, 248d), (s.ActiveLayer!.Transform.X, s.ActiveLayer.Transform.Y));
        w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.Alt | Shift);
        w.MouseUp(at(293, 298), MouseButton.Left);
        Assert.Equal(count, s.Document.Layers.Count);
        Assert.Equal(history, s.History.CurrentId);
    });

    [AvaloniaFact]
    public void Warp_keeps_the_pressed_point_offset_and_first_shift_axis() => Run((w, s, a, _, at) =>
    {
        w.StartWarp();
        Pump(w);
        var edit = s.WarpEdit!;
        var start = edit.Layer.WarpNodePosition(edit.Mesh.Points[5]);
        var press = at((int)Math.Round(start.X) + 3, (int)Math.Round(start.Y) + 1);
        w.MouseDown(press, MouseButton.Left);
        w.MouseMove(press + new Vector(8, 1), Left | Shift);
        w.MouseUp(press + new Vector(8, 12), MouseButton.Left, Shift);
        Assert.InRange(SKPoint.Distance(start + new SKPoint(8, 0), edit.Layer.WarpNodePosition(edit.Mesh.Points[5])), 0, .01f);
        w.Canvas.FinishWarp(keep: false);
        Assert.Null(s.Document.Find(a.Id)!.Warp);
    });

    [AvaloniaFact]
    public void Artboard_preview_and_release_keep_the_same_axis() => Run((w, s, _, _, at) =>
    {
        w.SelectTool(Tool.Artboard);
        w.Canvas.Fit();
        Pump(w);
        var label = new Vector(8, -9);
        w.MouseDown(at(0, 0) + label, MouseButton.Left);
        w.MouseMove(at(40, 10) + label, Left | Shift);
        Assert.Equal(0, w.Canvas.ArtboardPreviewOffset.Y);
        w.MouseUp(at(40, 60) + label, MouseButton.Left, Shift);
        Assert.Equal((40, 0), (s.ActiveArtboard!.X, s.ActiveArtboard.Y));
    });

    [AvaloniaTheory]
    [InlineData("ru", EditorTheme.Classic, 1360)]
    [InlineData("en", EditorTheme.LightNeutral, 1050)]
    [InlineData("ru", EditorTheme.LightNeutral, 1050)]
    [InlineData("en", EditorTheme.Classic, 1360)]
    public void Common_fields_move_two_live_layers_and_undo_once(string language, EditorTheme theme, int width)
    {
        var app = (App)Application.Current!;
        var before = (Locale.Language, app.CurrentTheme);
        Locale.Language = language;
        var w = new MainWindow { Width = width, Height = 850 };
        var (s, title, shape) = MakePoster();
        try
        {
            app.ApplyTheme(theme);
            w.Show();
            w.AddSession(s);
            w.ApplyEditorArrangement(EditorLayoutPreset.Modern, AiPanelPlacement.Sidebar, firstArrangement: true);
            w.SelectTool(Tool.Move);
            s.SelectLayer(title.Id);
            s.SelectLayer(shape.Id, extend: true);
            w.Canvas.Fit();
            Pump(w);
            T Field<T>(string name) where T : Control =>
                w.GetVisualDescendants().OfType<T>().Single(n => n.Name == name && n.IsEffectivelyVisible);
            var toggle = Field<CheckBox>("TransformTogether");
            var x = Field<NumericUpDown>("TransformX");
            Assert.Null(x.Value);
            var history = s.History.CurrentId;
            var start = (title.Transform, shape.Transform);
            if (language == "ru" && width == 1360) Assert.True(Screenshots.Save(w, "transform-individual-ru"));
            toggle.IsChecked = true;
            Pump(w);
            Assert.Equal(history, s.History.CurrentId);
            Assert.Equal((decimal)s.SelectionControlFrame().X, x.Value);
            Assert.True(Screenshots.Save(w, $"transform-together-{language}-{theme}"));
            x.Value += 20;
            Pump(w);
            Assert.Equal(start.Item1.X + 20, title.Transform.X, 3);
            Assert.Equal(start.Item2.X + 20, shape.Transform.X, 3);
            s.Undo();
            Assert.Equal(history, s.History.CurrentId);
            Assert.Equal(start, (s.Document.Find(title.Id)!.Transform, s.Document.Find(shape.Id)!.Transform));
        }
        finally
        {
            Close(w);
            Locale.Language = before.Language;
            app.ApplyTheme(before.CurrentTheme);
        }
    }
}
