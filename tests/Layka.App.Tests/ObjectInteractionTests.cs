using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Layka.App.Controls;
using Layka.Editing;
using Layka.Model;
using SkiaSharp;
using static Layka.App.Tests.StudioAcceptanceMatrixTests;

namespace Layka.App.Tests;

public class ObjectInteractionTests
{
    private const RawInputModifiers Left = RawInputModifiers.LeftMouseButton;
    private const RawInputModifiers Shift = RawInputModifiers.Shift;

    private static T Field<T>(MainWindow w, string name) where T : Control =>
        w.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static Point At(MainWindow window, float x, float y) =>
        window.Canvas.TranslatePoint(window.Canvas.ToScreen(new(x, y)), window)!.Value;

    private static void Click(MainWindow w, Control control)
    {
        var point = control.TranslatePoint(new(control.Bounds.Width / 2, control.Bounds.Height / 2), w)!.Value;
        w.MouseMove(point);
        w.MouseDown(point, MouseButton.Left);
        w.MouseUp(point, MouseButton.Left);
        Pump(w);
    }

    private static (EditorSession Editor, Layer A, Layer B, Layer C) Arrange(MainWindow w)
    {
        var editor = EditorSession.NewCanvas(860, 580, (SKColor)0xfff7f0df);
        editor.SetLayerLocks(editor.ActiveLayer!, LayerLocks.All);
        void Label(int x, int y, string text, int size) => editor.AddText(new(x, y),
            new TextStyle { Text = text, Size = size, Color = 0xff172b36, FontFamily = "Arial", Bold = true });
        Label(60, 45, "FORMA", 64);
        Label(633, 65, "STUDIO   /   03", 21);
        Label(60, 490, "01    —    03          /          GEOMETRY", 18);
        var a = editor.AddShape(new ShapeStyle(ShapeKind.Ellipse, 0xffee552d, 0), new SKRect(60, 185, 260, 385))!;
        var b = editor.AddShape(new ShapeStyle(ShapeKind.RoundedRectangle, 0xff247471, 0)
            { Corners = new CornerRadii(85, 16, 85, 16) }, new SKRect(300, 185, 500, 385))!;
        var c = editor.AddShape(new ShapeStyle(ShapeKind.Ellipse, 0xff172b36, 0), new SKRect(600, 185, 800, 385))!;
        w.Show();
        w.AddSession(editor);
        w.ApplyEditorArrangement(EditorLayoutPreset.Modern, AiPanelPlacement.Sidebar, firstArrangement: true);
        w.SelectTool(Tool.Move);
        editor.SelectLayer(b.Id);
        w.Canvas.AutoSelect = w.Canvas.ShowTransformControls = true;
        editor.View = editor.View with { SnapToDocumentBounds = false, Snap = true, SnapToLayers = true };
        Pump(w);
        w.Canvas.Fit();
        Pump(w);
        return (editor, a, b, c);
    }

    [AvaloniaTheory]
    [InlineData("ru", EditorTheme.Classic, 1360)]
    [InlineData("ru", EditorTheme.LightNeutral, 1050)]
    [InlineData("en", EditorTheme.Classic, 1050)]
    [InlineData("en", EditorTheme.LightNeutral, 1360)]
    public void Measure_drag_snap_and_set_an_exact_interval(string language, EditorTheme theme, int width)
    {
        var app = (App)Application.Current!;
        var before = (Locale.Language, app.CurrentTheme);
        Locale.Language = language;
        var w = new MainWindow { Width = width, Height = 840 };
        try
        {
            app.ApplyTheme(theme);
            var (s, a, b, c) = Arrange(w);
            var state = s.History.CurrentId;
            w.MouseMove(At(w, 700, 285));
            w.Canvas.ModifierKeyChanged(Key.LeftAlt, 0, true);
            Pump(w);
            Assert.True(Screenshots.Save(w, $"object-measure-{language}-{theme}"));
            w.Canvas.ModifierKeyChanged(Key.LeftAlt, KeyModifiers.Alt, false);
            Assert.Equal(state, s.History.CurrentId);
            Assert.Same(b, s.ActiveLayer);
            w.MouseDown(At(w, 400, 285), MouseButton.Left);
            w.MouseMove(At(w, 428, 290), Left | Shift);
            w.Canvas.ModifierKeyChanged(Key.LeftCtrl, KeyModifiers.Shift, true);
            Assert.InRange(b.ControlBounds.Left, 327, 329);
            Assert.Equal(185, b.ControlBounds.Top, 1);
            w.Canvas.ModifierKeyChanged(Key.LeftCtrl, KeyModifiers.Shift | KeyModifiers.Control, false);
            Pump(w);
            Assert.Equal(330, b.ControlBounds.Left, 1);
            Assert.Equal(185, b.ControlBounds.Top, 1);
            Assert.Equal("+30", Field<TextBlock>(w, "TransformDeltaX").Text);
            Assert.False(Field<TextBlock>(w, "TransformDeltaY").IsVisible);
            Assert.True(Screenshots.Save(w, $"object-guides-{language}-{theme}"));
            w.MouseUp(At(w, 428, 290), MouseButton.Left, Shift);
            Pump(w);
            Assert.False(Field<TextBlock>(w, "TransformDeltaX").IsVisible);
            s.SelectObjects([a.Id, b.Id, c.Id], false);
            Pump(w);
            var gap = w.GetVisualDescendants().OfType<NumericUpDown>().Single(n => n.Name == "ObjectGap");
            gap.Value = 32;
            Pump(w);
            var apply = w.GetVisualDescendants().OfType<Button>().Single(n => n.Name == "SetHorizontalGap");
            Click(w, apply);
            Assert.Equal(32, b.ControlBounds.Left - a.ControlBounds.Right, 1);
            Assert.Equal(32, c.ControlBounds.Left - b.ControlBounds.Right, 1);
            Assert.True(Screenshots.Save(w, $"object-gap-{language}-{theme}"));
            s.Undo();
            Assert.Equal(330, s.Document.Find(b.Id)!.ControlBounds.Left, 1);
        }
        finally
        {
            Close(w);
            Locale.Language = before.Language;
            app.ApplyTheme(before.CurrentTheme);
        }
    }

    [AvaloniaFact]
    public void Signed_offsets_follow_actual_coordinates_and_disappear_on_cancel()
    {
        var language = Locale.Language;
        Locale.Language = "ru";
        var w = new MainWindow { Width = 1360, Height = 850 };
        try
        {
            var (s, _, b, _) = Arrange(w);
            s.View = s.View with { Snap = false };
            w.Canvas.ZoomTo(1);
            Pump(w);
            var original = b.Transform;
            var history = s.History.CurrentId;
            w.MouseDown(At(w, 400, 285), MouseButton.Left);
            w.MouseMove(At(w, 430, 270), Left);
            Pump(w);
            Assert.Equal("+30", Field<TextBlock>(w, "TransformDeltaX").Text);
            Assert.Equal("-15", Field<TextBlock>(w, "TransformDeltaY").Text);
            Assert.Equal(330m, Field<NumericUpDown>(w, "TransformX").Value);
            Assert.Equal(170m, Field<NumericUpDown>(w, "TransformY").Value);
            Assert.True(Screenshots.Save(w, "object-offset-ru"));
            w.KeyPressQwerty(PhysicalKey.Escape, 0);
            w.MouseUp(At(w, 430, 270), MouseButton.Left);
            Pump(w);
            Assert.False(Field<TextBlock>(w, "TransformDeltaX").IsVisible);
            Assert.False(Field<TextBlock>(w, "TransformDeltaY").IsVisible);
            Assert.Equal(original, s.ActiveLayer!.Transform);
            Assert.Equal(history, s.History.CurrentId);
        }
        finally { Close(w); Locale.Language = language; }
    }

    [AvaloniaFact]
    public void Free_transform_offsets_restart_at_each_press_and_do_not_follow_pivot_edits()
    {
        var app = (App)Application.Current!;
        var before = (Locale.Language, app.CurrentTheme);
        Locale.Language = "en";
        var w = new MainWindow { Width = 1050, Height = 840 };
        try
        {
            app.ApplyTheme(EditorTheme.LightNeutral);
            var (s, _, b, _) = Arrange(w);
            var original = b.Transform;
            s.View = s.View with { Snap = false };
            w.Canvas.Focus();
            w.KeyPressQwerty(PhysicalKey.T, RawInputModifiers.Control);
            Pump(w);
            w.Canvas.ZoomTo(1);
            Pump(w);
            foreach (var (from, to, delta) in new[] { (355, 395, "+40"), (395, 382, "-13") })
            {
                w.MouseDown(At(w, from, 285), MouseButton.Left);
                w.MouseMove(At(w, to, 285), Left);
                Pump(w);
                Assert.Equal(delta, Field<TextBlock>(w, "TransformDeltaX").Text);
                Assert.False(Field<TextBlock>(w, "TransformDeltaY").IsVisible);
                Assert.Equal(to + 45m, Field<NumericUpDown>(w, "PivotX").Value);
                if (to == 382) Assert.True(Screenshots.Save(w, "object-free-offset-en"));
                w.MouseUp(At(w, to, 285), MouseButton.Left);
                Pump(w);
                Assert.False(Field<TextBlock>(w, "TransformDeltaX").IsVisible);
            }
            w.MouseDown(At(w, 427, 285), MouseButton.Left);
            w.MouseMove(At(w, 445, 290), Left);
            Pump(w);
            Assert.False(Field<TextBlock>(w, "TransformDeltaX").IsVisible);
            Assert.False(Field<TextBlock>(w, "TransformDeltaY").IsVisible);
            w.MouseUp(At(w, 445, 290), MouseButton.Left);
            w.KeyPressQwerty(PhysicalKey.Escape, 0);
            Assert.Equal(original, s.ActiveLayer!.Transform);
        }
        finally
        {
            Close(w);
            Locale.Language = before.Language;
            app.ApplyTheme(before.CurrentTheme);
        }
    }

    [AvaloniaFact]
    public void Alt_drag_starts_a_copy_run_and_ctrl_j_continues_the_step()
    {
        var w = new MainWindow { Width = 1360, Height = 850 };
        try
        {
            var (s, _, b, _) = Arrange(w);
            s.View = s.View with { Snap = false };
            var count = s.Document.Layers.Count;
            w.MouseDown(At(w, 400, 285), MouseButton.Left, RawInputModifiers.Alt);
            w.MouseMove(At(w, 460, 315), Left | RawInputModifiers.Alt);
            w.MouseUp(At(w, 460, 315), MouseButton.Left, RawInputModifiers.Alt);
            Assert.Equal(count + 1, s.Document.Layers.Count);
            var copy = s.ActiveLayer!.ControlBounds;
            var step = copy.Location - b.ControlBounds.Location;
            Assert.InRange(step.X, 59, 61);
            w.Canvas.Focus();
            w.KeyPressQwerty(PhysicalKey.J, RawInputModifiers.Control);
            Assert.Equal(count + 2, s.Document.Layers.Count);
            Assert.Equal(copy.Location + step, s.ActiveLayer!.ControlBounds.Location);
            s.Undo();
            Assert.Equal(count + 1, s.Document.Layers.Count);
        }
        finally { Close(w); }
    }

    [AvaloniaFact]
    public void Compact_free_transform_groups_size_and_styles_with_scale_and_separates_rotation()
    {
        var app = (App)Application.Current!;
        var before = (Locale.Language, app.CurrentTheme);
        Locale.Language = "ru";
        var w = new MainWindow { Width = 1050, Height = 620 };
        try
        {
            app.ApplyTheme(EditorTheme.LightNeutral);
            Arrange(w);
            w.Canvas.Focus();
            w.KeyPressQwerty(PhysicalKey.T, RawInputModifiers.Control);
            Pump(w);
            var width = Field<NumericUpDown>(w, "FreeWidth");
            width.Value = 120;
            Pump(w);
            var size = Field<TextBlock>(w, "FreeTransformSize");
            var styles = Field<Control>(w, "ScaleStyles");
            var angle = Field<NumericUpDown>(w, "FreeRotation");
            double Top(Control c) => c.TranslatePoint(default, w)!.Value.Y;
            double Gap(Control a, Control b) => Top(b) - Top(a) - a.Bounds.Height;
            Assert.InRange(Gap(width, size), 3, 12);
            Assert.InRange(Gap(size, styles), 4, 14);
            Assert.True(Gap(styles, angle) >= 20);
            Assert.True(Screenshots.Save(w, "object-size-ru-light"));
            w.Canvas.Focus();
            w.KeyPressQwerty(PhysicalKey.Escape, 0);
        }
        finally
        {
            Close(w);
            Locale.Language = before.Language;
            app.ApplyTheme(before.CurrentTheme);
        }
    }

    [AvaloniaFact]
    public void Size_and_rotation_readouts_follow_preview_and_escape_restores_geometry()
    {
        var language = Locale.Language;
        Locale.Language = "ru";
        var w = new MainWindow { Width = 1360, Height = 850 };
        try
        {
            var (s, _, b, _) = Arrange(w);
            var original = b.Transform;
            s.View = s.View with { Snap = false };
            w.Canvas.Focus();
            w.KeyPressQwerty(PhysicalKey.T, RawInputModifiers.Control);
            Pump(w);
            w.MouseDown(At(w, 500, 385), MouseButton.Left);
            w.MouseMove(At(w, 540, 425), Left);
            Pump(w);
            Assert.InRange(b.ControlBounds.Width, 238, 242);
            Assert.StartsWith("240 × 240", Field<TextBlock>(w, "FreeTransformSize").Text);
            Assert.Equal(120m, Field<NumericUpDown>(w, "FreeWidth").Value);
            Assert.False(Field<TextBlock>(w, "TransformDeltaX").IsVisible);
            Assert.True(Screenshots.Save(w, "object-size-ru"));
            w.MouseUp(At(w, 540, 425), MouseButton.Left);
            w.MouseDown(At(w, 420, 120), MouseButton.Left);
            w.MouseMove(At(w, 510, 145), Left | Shift);
            Pump(w);
            Assert.Equal(30, s.Transform!.Rotation, 2);
            Assert.True(Screenshots.Save(w, "object-rotate-ru"));
            w.MouseUp(At(w, 510, 145), MouseButton.Left, Shift);
            w.KeyPressQwerty(PhysicalKey.Escape, 0);
            Assert.Equal(original, s.ActiveLayer!.Transform);
        }
        finally { Close(w); Locale.Language = language; }
    }

    [AvaloniaFact]
    public void Marquee_commits_once_adds_with_shift_and_cancels_without_touching_history()
    {
        var w = new MainWindow { Width = 1360, Height = 850 };
        try
        {
            var (s, a, b, c) = Arrange(w);
            var before = s.History.CurrentId;
            w.MouseDown(At(w, 40, 145), MouseButton.Left);
            w.MouseMove(At(w, 550, 430), Left);
            Pump(w);
            Assert.True(Screenshots.Save(w, "object-marquee"));
            w.MouseUp(At(w, 550, 430), MouseButton.Left);
            Assert.True(s.Document.SelectedLayerIds.SetEquals([a.Id, b.Id]));
            w.MouseDown(At(w, 830, 420), MouseButton.Left, Shift);
            w.MouseMove(At(w, 570, 160), Left | Shift);
            w.MouseUp(At(w, 570, 160), MouseButton.Left, Shift);
            Assert.True(s.Document.SelectedLayerIds.SetEquals([a.Id, b.Id, c.Id]));
            w.MouseDown(At(w, 25, 145), MouseButton.Left);
            w.MouseMove(At(w, 270, 390), Left);
            w.KeyPressQwerty(PhysicalKey.Escape, 0);
            w.MouseUp(At(w, 270, 390), MouseButton.Left);
            Assert.True(s.Document.SelectedLayerIds.SetEquals([a.Id, b.Id, c.Id]));
            Assert.Equal(before, s.History.CurrentId);
            Assert.Null(s.Selection);
        }
        finally { Close(w); }
    }

    [AvaloniaFact]
    public void Stack_menu_previews_without_selecting_and_click_picks_the_lower_layer()
    {
        var language = Locale.Language;
        Locale.Language = "ru";
        var w = new MainWindow { Width = 1360, Height = 850 };
        try
        {
            var (s, a, b, c) = Arrange(w);
            s.BeginTransform()!.MoveBy(-140, 0);
            s.CommitTransform();
            s.SelectLayer(c.Id);
            Pump(w);
            var state = s.History.CurrentId;
            var p = At(w, 220, 275);
            w.MouseMove(p);
            w.MouseDown(p, MouseButton.Right);
            w.MouseUp(p, MouseButton.Right);
            Pump(w);
            var menu = Assert.Single(w.GetVisualDescendants().OfType<MenuFlyoutPresenter>());
            var stack = menu.Items.OfType<MenuItem>().Single(item => item.Name == "PickLayer");
            var choices = stack.Items.OfType<MenuItem>().ToArray();
            Assert.Equal(b.Name, choices[0].Header);
            Assert.Equal(a.Name, choices[1].Header);
            stack.IsSubMenuOpen = true;
            Pump(w);
            var entry = choices[1];
            w.MouseMove(entry.TranslatePoint(new(16, 10), w)!.Value);
            Pump(w);
            Assert.True(Screenshots.Save(w, "object-stack-ru"));
            Assert.Same(c, s.ActiveLayer);
            Click(w, entry);
            Assert.Same(a, s.ActiveLayer);
            Assert.Equal(state, s.History.CurrentId);
        }
        finally { Close(w); Locale.Language = language; }
    }

    [Fact]
    public void Cursor_follows_the_visible_edge_after_a_quarter_turn()
    {
        SKPoint[] frame = [new(40, 0), new(40, 70), new(0, 70), new(0, 0)];
        Assert.Equal(StandardCursorType.SizeWestEast, CanvasView.FrameCursor(TransformHandle.Top, frame));
        Assert.Equal(StandardCursorType.SizeNorthSouth, CanvasView.FrameCursor(TransformHandle.Left, frame));
        Assert.Equal(StandardCursorType.TopRightCorner, CanvasView.FrameCursor(TransformHandle.TopLeft, frame));
    }
}
