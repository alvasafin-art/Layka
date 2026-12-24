using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Layka.Editing;
using Layka.IO;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;
using static Layka.App.Tests.StudioAcceptanceMatrixTests;

namespace Layka.App.Tests;

public class FreeTransformTests
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;
    private const RawInputModifiers Shift = RawInputModifiers.Shift;
    private const RawInputModifiers Left = RawInputModifiers.LeftMouseButton;

    private static T Field<T>(MainWindow w, string name) where T : Control =>
        w.GetVisualDescendants().OfType<T>().Single(n => n.Name == name && n.IsEffectivelyVisible);

    private static void Begin(MainWindow w)
    {
        w.Canvas.Focus();
        w.KeyPressQwerty(PhysicalKey.T, Ctrl);
        Pump(w);
    }

    [AvaloniaTheory]
    [InlineData("ru", EditorTheme.Classic, 1360)]
    [InlineData("ru", EditorTheme.LightNeutral, 1050)]
    [InlineData("en", EditorTheme.Classic, 1050)]
    [InlineData("en", EditorTheme.LightNeutral, 1360)]
    public void Inspector_edits_one_selection_and_escape_restores_it(string language, EditorTheme theme, int width)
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
            s.SelectLayer(title.Id);
            foreach (var item in s.Document.Layers.Where(l => l.Shape != null || l.Text?.Text.StartsWith("дизайн") == true))
                s.SelectLayer(item.Id, extend: true);
            w.Canvas.Fit();
            var id = s.History.CurrentId;
            var original = (title.Transform, shape.Transform);
            Begin(w);
            Assert.NotNull(s.FreeTransform);
            Assert.True(Field<Button>(w, "ApplyFreeTransform").IsEnabled);
            var widthBox = Field<NumericUpDown>(w, "FreeWidth");
            widthBox.Value = 85;
            Pump(w);
            Assert.Equal(85, (double)Field<NumericUpDown>(w, "FreeHeight").Value!, 2);
            Field<NumericUpDown>(w, "FreeRotation").Value = -10;
            Pump(w);
            Assert.Equal(-10, title.Transform.Rotation, 3);
            Assert.True(Screenshots.Save(w, $"free-transform-{language}-{theme}"));
            if (language == "ru" && theme == EditorTheme.Classic)
            {
                var modes = Field<ComboBox>(w, "TransformMode");
                modes.IsDropDownOpen = true;
                Pump(w);
                Assert.True(Screenshots.Save(w, "free-modes-ru"));
                modes.IsDropDownOpen = false;
                Pump(w);
            }
            Assert.Equal(id, s.History.CurrentId);
            w.Canvas.Focus();
            w.KeyPressQwerty(PhysicalKey.Escape, 0);
            Assert.Null(s.FreeTransform);
            Assert.False(s.IsInteracting);
            Assert.Equal(id, s.History.CurrentId);
            Assert.Equal(original, (s.Document.Find(title.Id)!.Transform, s.Document.Find(shape.Id)!.Transform));
        }
        finally
        {
            Close(w);
            Locale.Language = before.Language;
            app.ApplyTheme(before.CurrentTheme);
        }
    }

    private static void Run(Action<MainWindow, EditorSession, Layer, Func<int, int, Point>> test)
    {
        var w = new MainWindow { Width = 1350, Height = 850 };
        var s = EditorSession.NewCanvas(800, 600, SKColors.White);
        var bitmap = Pixels.NewColor(100, 100);
        bitmap.Erase(SKColors.Coral);
        var layer = s.AddImageLayer("Box", bitmap, new(250, 250), fit: false);
        try
        {
            w.Show();
            w.AddSession(s);
            s.View = s.View with { Snap = false };
            w.Canvas.ZoomTo(1);
            Begin(w);
            test(w, s, layer, (x, y) => w.Canvas.TranslatePoint(w.Canvas.ToScreen(new(x, y)), w)!.Value);
        }
        finally { Close(w); }
    }

    [AvaloniaFact]
    public void Gestures_and_shortcuts_keep_one_undo_per_application() => Run((w, s, a, at) =>
    {
        var id = s.History.CurrentId;
        w.MouseDown(at(220, 220), MouseButton.Left);
        w.MouseMove(at(250, 230), Left);
        w.MouseUp(at(250, 230), MouseButton.Left);
        Assert.Equal(230, a.Transform.X);
        w.MouseDown(at(330, 310), MouseButton.Left);
        w.MouseMove(at(350, 330), Left);
        w.MouseUp(at(350, 330), MouseButton.Left);
        Assert.Equal(120, a.Transform.Width, 3);
        Assert.Equal(id, s.History.CurrentId);
        w.KeyPressQwerty(PhysicalKey.Enter, 0);
        var applied = s.History.CurrentId;
        Assert.NotEqual(id, applied);
        Assert.False(s.IsInteracting);
        w.KeyPressQwerty(PhysicalKey.T, Ctrl | Shift | RawInputModifiers.Alt);
        Assert.Equal(3, s.Document.Layers.Count);
        Assert.Equal(144, s.ActiveLayer!.Transform.Width, 3);
        s.Undo();
        Assert.Equal(applied, s.History.CurrentId);
        w.KeyPressQwerty(PhysicalKey.T, Ctrl | Shift);
        Assert.Equal(2, s.Document.Layers.Count);
        Assert.Equal(144, s.ActiveLayer!.Transform.Width, 3);
        s.Undo();
        s.Undo();
        Assert.Equal(id, s.History.CurrentId);
    });

    [AvaloniaFact]
    public void Pivot_drag_outside_and_rotate_with_shift() => Run((w, s, a, at) =>
    {
        w.MouseDown(at(250, 250), MouseButton.Left);
        w.MouseMove(at(140, 250), Left);
        w.MouseUp(at(140, 250), MouseButton.Left);
        Assert.Equal(new SKPoint(140, 250), s.FreeTransform!.Pivot);
        Assert.Equal(200, a.Transform.X);
        Field<ComboBox>(w, "TransformMode").SelectedIndex = 1;
        Pump(w);
        w.MouseDown(at(300, 250), MouseButton.Left);
        w.MouseMove(at(295, 291), Left | Shift);
        w.MouseUp(at(295, 291), MouseButton.Left, Shift);
        Assert.Equal(15, a.Transform.Rotation, 4);
        Assert.InRange(SKPoint.Distance(s.FreeTransform.Pivot, new(140, 250)), 0, .001f);
        w.KeyPressQwerty(PhysicalKey.Escape, 0);
        Assert.Equal(0, s.ActiveLayer!.Transform.Rotation);
    });

    [AvaloniaFact]
    public async Task Save_finishes_the_session_and_writes_the_visible_placement()
    {
        var path = Path.Combine(Path.GetTempPath(), $"layka-transform-{Guid.NewGuid():N}.lk");
        var w = new MainWindow { Width = 1280, Height = 850 };
        var s = EditorSession.NewCanvas(400, 300, SKColors.Coral);
        try
        {
            w.Show();
            w.AddSession(s);
            var before = s.History.CurrentId;
            Begin(w);
            Field<NumericUpDown>(w, "FreeRotation").Value = 30;
            Field<NumericUpDown>(w, "FreeWidth").Value = 75;
            var placement = s.ActiveLayer!.Transform;
            Assert.Null(await w.SaveTo(s, path));
            Assert.False(s.IsInteracting);
            Assert.False(s.IsModified);
            Assert.Null(s.FreeTransform);
            Assert.Equal(placement, ProjectFile.Load(path).ActiveLayer!.Transform);
            s.Undo();
            Assert.Equal(before, s.History.CurrentId);
            Assert.True(s.IsModified);
        }
        finally { Close(w); File.Delete(path); }
    }

    [AvaloniaFact]
    public void Buttons_change_anchor_rotate_reset_and_commit_without_leaving_stale_controls() => Run((w, s, a, _) =>
    {
        void Click(string name)
        {
            var button = Field<Button>(w, name);
            button.BringIntoView();
            Pump(w);
            var center = button.TranslatePoint(new(button.Bounds.Width / 2, button.Bounds.Height / 2), w)!.Value;
            w.MouseMove(center);
            w.MouseDown(center, MouseButton.Left);
            w.MouseUp(center, MouseButton.Left);
            Pump(w);
        }
        var before = s.History.CurrentId;
        var original = a.Transform;
        Click("Pivot0");
        Assert.Equal(new SKPoint(200, 200), s.FreeTransform!.Pivot);
        Click("RotateRight90");
        Assert.Equal(90, a.Transform.Rotation);
        Assert.Equal(new SKPoint(150, 250), a.Transform.Center);
        Click("ResetFreeTransform");
        Assert.Equal(original, s.ActiveLayer!.Transform);
        Assert.Equal(before, s.History.CurrentId);
        Click("RotateLeft90");
        Click("ApplyFreeTransform");
        Assert.Null(s.FreeTransform);
        Assert.Equal(-90, s.ActiveLayer!.Transform.Rotation);
        s.Undo();
        Assert.Equal(before, s.History.CurrentId);
        Assert.Equal(original, s.ActiveLayer!.Transform);
    });

    [AvaloniaFact]
    public void Tab_switch_finishes_the_transform_before_changing_the_canvas() => Run((w, s, a, _) =>
    {
        var history = s.History.CurrentId;
        Field<NumericUpDown>(w, "FreeRotation").Value = 35;
        w.AddSession(EditorSession.NewCanvas(400, 200));
        Pump(w);
        Assert.False(s.IsInteracting);
        Assert.Null(s.FreeTransform);
        Assert.Equal(35, a.Transform.Rotation);
        s.Undo();
        Assert.Equal(history, s.History.CurrentId);
    });

    [AvaloniaFact]
    public void Unlinked_handle_scales_freely_and_shift_temporarily_links_it() => Run((w, s, a, at) =>
    {
        var link = Field<Avalonia.Controls.Primitives.ToggleButton>(w, "LinkObjectSize");
        link.BringIntoView();
        Pump(w);
        var p = link.TranslatePoint(new Point(12, 12), w)!.Value;
        w.MouseMove(p);
        w.MouseDown(p, MouseButton.Left);
        w.MouseUp(p, MouseButton.Left);
        Assert.True(link.IsChecked == false, $"Link at {p} hit {w.InputHitTest(p)}. Enabled {link.IsEffectivelyEnabled}. Bounds {link.Bounds}");
        w.MouseDown(at(300, 250), MouseButton.Left);
        w.MouseMove(at(350, 250), Left);
        Assert.Equal(150, a.Transform.Width, 3);
        Assert.Equal(100, a.Transform.Height, 3);
        w.MouseUp(at(350, 250), MouseButton.Left, Shift);
        Assert.Equal(150, a.Transform.Height, 3);
        w.KeyPressQwerty(PhysicalKey.Escape, 0);
        Assert.Equal(100, s.ActiveLayer!.Transform.Width);
    });

    [AvaloniaFact]
    public void Single_shape_exposes_warp_without_converting_on_cancel()
    {
        var app = (App)Application.Current!;
        var before = (Locale.Language, app.CurrentTheme);
        Locale.Language = "ru";
        var w = new MainWindow { Width = 1360, Height = 850 };
        var (s, _, shape) = MakePoster();
        var style = shape.Shape;
        try
        {
            app.ApplyTheme(EditorTheme.Classic);
            w.Show();
            w.AddSession(s);
            w.ApplyEditorArrangement(EditorLayoutPreset.Modern, AiPanelPlacement.Sidebar, firstArrangement: true);
            w.Canvas.Fit();
            Begin(w);
            Field<ComboBox>(w, "TransformMode").SelectedIndex = 5;
            Pump(w);
            Assert.NotNull(s.WarpEdit);
            Assert.True(Screenshots.Save(w, "free-warp-ru"));
            w.Canvas.Focus();
            w.KeyPressQwerty(PhysicalKey.Escape, 0);
            Assert.Null(s.FreeTransform);
            Assert.Equal(style, s.ActiveLayer!.Shape);
            Assert.False(s.ActiveLayer.IsSmartObject);
        }
        finally
        {
            Close(w);
            Locale.Language = before.Language;
            app.ApplyTheme(before.CurrentTheme);
        }
    }

    [AvaloniaFact]
    public void Warp_can_return_to_scale_and_escape_restores_the_original() => Run((w, s, a, at) =>
    {
        var before = s.History.CurrentId;
        Field<ComboBox>(w, "TransformMode").SelectedIndex = 5;
        Pump(w);
        Assert.NotNull(s.WarpEdit);
        w.MouseDown(at(233, 233), MouseButton.Left);
        w.MouseMove(at(240, 220), Left);
        w.MouseUp(at(240, 220), MouseButton.Left);
        Field<ComboBox>(w, "TransformMode").SelectedIndex = 0;
        Pump(w);
        Assert.Null(s.WarpEdit);
        Assert.NotNull(a.Warp);
        Assert.NotNull(s.FreeTransform);
        w.Canvas.Focus();
        w.KeyPressQwerty(PhysicalKey.Escape, 0);
        Assert.Null(s.ActiveLayer!.Warp);
        Assert.Equal(before, s.History.CurrentId);
    });
}
