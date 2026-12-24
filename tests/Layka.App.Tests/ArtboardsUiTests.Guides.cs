using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using Layka.Editing;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Tests;

public partial class ArtboardsUiTests
{
    [AvaloniaTheory]
    [InlineData(EditorTheme.Classic, "ru", "terracotta", 1440)]
    [InlineData(EditorTheme.LightNeutral, "en", "blue", 1040)]
    public async Task Alt_drag_tints_the_copy_and_previews_the_same_spacing_that_release_commits(
        EditorTheme theme, string language, string accent, int width)
    {
        Settings.Persist = false;
        var app = Assert.IsType<App>(Application.Current);
        var previous = (app.CurrentTheme, app.CurrentAccent, Locale.Language);
        Locale.Language = language;
        var window = new MainWindow { Width = width, Height = 860 };
        var canvas = window.Canvas;
        var session = EditorSession.NewCanvas(240, 312);
        session.Document.Layers.Add(Poster(day: false));
        session.ConvertToArtboards(language == "ru" ? "Сумерки" : "Dusk", -404, 48);
        session.AddArtboard(language == "ru" ? "Рассвет" : "Dawn", SKRectI.Create(-100, 48, 240, 312));
        session.Document.Layers.Add(Poster(day: true));
        var source = session.ActiveArtboard!;
        app.ApplyTheme(theme, accent);
        window.Show();
        try
        {
            window.AddSession(session);
            window.SelectTool(Tool.Artboard);
            Pump();
            canvas.Fit();
            if (width < 1200) canvas.ZoomTo(.65);
            await Settle(canvas);
            var history = session.History.CurrentId;
            var toggle = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ToggleOtherArtboards");
            var create = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ArtboardFromSelection");
            Assert.Equal(language == "ru" ? "Создать по выделению" : "Create from Selection", create.Content);
            Assert.False(create.IsEffectivelyEnabled);
            var surface = create.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>()
                .Single(p => p.Name == "PART_ContentPresenter");
            Assert.Equal(toggle.Background, surface.Background);
            Assert.Equal(toggle.CornerRadius, surface.CornerRadius);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b => b.Name == "DrawArtboard");
            Assert.Equal(Locale.T("Hide Other Artboards"), toggle.Content);
            Assert.Equal(1, canvas.VisibleNeighborArtboards);
            ClickArtboardButton(window, "ToggleOtherArtboards");
            await Settle(canvas);
            Assert.Equal(Locale.T("Show All Artboards"), toggle.Content);
            Assert.Equal(0, canvas.VisibleNeighborArtboards);
            Assert.Equal(source.Id, Assert.Single(session.VisibleArtboards).Id);
            Assert.Equal(2, session.Artboards.Count);
            Assert.True(Screenshots.Save(window, $"artboard-hidden-{accent}"));
            ClickArtboardButton(window, "ToggleOtherArtboards");
            await Settle(canvas);
            Assert.Equal(1, canvas.VisibleNeighborArtboards);
            Assert.Equal(Locale.T("Hide Other Artboards"), toggle.Content);
            Point At(float x, float y) => canvas.TranslatePoint(canvas.ToScreen(new(x, y)), window)!.Value;
            var start = At(120, 160);
            var end = At(421, 163);
            var alt = RawInputModifiers.Alt;
            window.MouseDown(start, MouseButton.Left, alt);
            window.MouseMove(end, alt | RawInputModifiers.LeftMouseButton);
            Assert.Equal(SKRect.Create(304, 0, 240, 312), canvas.ArtboardCopyPreviewBounds);
            canvas.ModifierKeyChanged(Key.LeftCtrl, KeyModifiers.Alt, true);
            Assert.Equal(SKRect.Create(301, 3, 240, 312), canvas.ArtboardCopyPreviewBounds);
            canvas.ModifierKeyChanged(Key.LeftCtrl, KeyModifiers.Alt, false);
            Assert.Equal(SKRect.Create(304, 0, 240, 312), canvas.ArtboardCopyPreviewBounds);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!canvas.ArtboardCopyPreviewReady) await Task.Delay(5, timeout.Token);
            await Settle(canvas);
            Assert.True(Screenshots.Save(window, $"artboard-alt-{accent}"));
            var original = Sample(window, canvas, session, source, 30, 30);
            var tinted = Sample(window, canvas, session, source, 334, 30);
            var color = Palette.Accent.Color;
            Assert.InRange(Math.Abs(tinted.Red - (original.Red * 187 + color.R * 68) / 255), 0, 3);
            Assert.InRange(Math.Abs(tinted.Green - (original.Green * 187 + color.G * 68) / 255), 0, 3);
            Assert.Equal(history, session.History.CurrentId);
            window.MouseUp(end, MouseButton.Left, alt);
            await Settle(canvas);
            Assert.Null(canvas.ArtboardCopyPreviewBounds);
            Assert.Equal(SKRectI.Create(204, 48, 240, 312), session.ActiveArtboard!.Bounds);
            Assert.True(Screenshots.Save(window, $"artboard-released-{accent}"));
            Assert.Equal(original, Sample(window, canvas, session, session.ActiveArtboard, 30, 30));
            session.Undo();
            Assert.Equal(history, session.History.CurrentId);
            Assert.Equal(2, session.Artboards.Count);

            window.SelectTool(Tool.Move);
            await Settle(canvas);
            start = At(0, 0) + new Vector(10, -10);
            end = start + (At(-61, -3) - At(0, 0));
            window.MouseDown(start, MouseButton.Left);
            session.View = session.View with { Snap = false };
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Assert.Equal(new Vector(-61 * canvas.UnitsPerPixel, -3 * canvas.UnitsPerPixel), canvas.ArtboardPreviewOffset);
            session.View = session.View with { Snap = true };
            window.MouseMove(start, RawInputModifiers.LeftMouseButton);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Assert.Equal(new Vector(-64 * canvas.UnitsPerPixel, 0), canvas.ArtboardPreviewOffset);
            window.MouseUp(end, MouseButton.Left);
            Assert.Equal(SKRectI.Create(-164, 48, 240, 312), session.ActiveArtboard!.Bounds);
        }
        finally
        {
            session.MarkEmbeddedSaved();
            window.Close();
            Locale.Language = previous.Language;
            app.ApplyTheme(previous.CurrentTheme, previous.CurrentAccent);
        }

        Layer Poster(bool day)
        {
            var pixels = Pixels.NewColor(240, 312);
            using var art = new SKCanvas(pixels);
            using var paint = new SKPaint { IsAntialias = true };
            art.Clear(day ? new SKColor(255, 244, 218) : new SKColor(53, 67, 102));
            paint.Color = day ? new SKColor(238, 111, 66) : new SKColor(255, 230, 181);
            art.DrawCircle(day ? 159 : 81, 105, 44, paint);
            paint.Color = day ? new SKColor(228, 164, 118) : new SKColor(111, 135, 172);
            art.DrawCircle(day ? 25 : 215, 325, 185, paint);
            paint.Color = day ? new SKColor(156, 70, 52) : new SKColor(33, 42, 68);
            art.DrawCircle(day ? 230 : 10, 377, 192, paint);
            return Layer.Raster(language == "ru" ? "Пейзаж" : "Landscape", pixels);
        }
    }
}
