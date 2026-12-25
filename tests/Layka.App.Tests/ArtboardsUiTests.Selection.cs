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
    [InlineData(EditorTheme.Classic, "ru", 1480)]
    [InlineData(EditorTheme.LightNeutral, "en", 1040)]
    public async Task Artboard_multiselect_from_canvas_and_tree_aligns_and_moves_together(EditorTheme theme, string language, int width)
    {
        Settings.Persist = false;
        var app = Assert.IsType<App>(Application.Current);
        var previous = (app.CurrentTheme, app.CurrentAccent, Locale.Language);
        Locale.Language = language;
        var window = new MainWindow { Width = width, Height = 866 };
        var canvas = window.Canvas;
        var editor = PosterProject(language);
        app.ApplyTheme(theme, "blue");
        window.Show();
        try
        {
            window.AddSession(editor);
            window.SelectTool(Tool.Artboard);
            Pump();
            canvas.FitAllArtboards();
            await Settle(canvas);
            var history = editor.History.CurrentId;
            Artboard Board(int i) => editor.Artboards[i];
            NumericUpDown Field(string name) => window.GetVisualDescendants().OfType<NumericUpDown>().Single(c => c.Name == name);
            Point At(int i, int x, int y) => canvas.TranslatePoint(canvas.ToScreen(new(
                Board(i).X - editor.ActiveArtboard!.X + x, Board(i).Y - editor.ActiveArtboard.Y + y)), window)!.Value;
            Border Header(int i) => window.GetVisualDescendants().OfType<Border>().Single(row =>
                row.Name == "ArtboardLayerRow" && row.Tag is Artboard board && board.Id == Board(i).Id);
            void ShiftClick(Point point)
            {
                window.MouseMove(point, RawInputModifiers.Shift);
                window.MouseDown(point, MouseButton.Left, RawInputModifiers.Shift);
                window.MouseUp(point, MouseButton.Left, RawInputModifiers.Shift);
                Pump();
            }
            ShiftClick(At(0, 120, 160));
            Assert.Equal(2, editor.SelectedArtboardCount);
            Assert.False(window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DistributeHorizontal").IsEffectivelyEnabled);
            var header = Header(1);
            ShiftClick(header.TranslatePoint(new(header.Bounds.Width / 2, header.Bounds.Height / 2), window)!.Value);
            Assert.Equal(3, editor.SelectedArtboardCount);
            Assert.Equal(history, editor.History.CurrentId);
            for (int i = 0; i < 3; i++) Assert.Equal(Palette.Selected, Header(i).Background);
            ClickArtboardButton(window, "AlignTop");
            Assert.All(editor.Artboards, b => Assert.Equal(-24, b.Y));
            ClickArtboardButton(window, "DistributeHorizontal");
            Assert.Equal(0, Board(1).X);
            Assert.Equal(-24m, Field("ArtboardsY").Value);
            Field("ObjectGap").Value = 40;
            var aligned = editor.History.CurrentId;
            ClickArtboardButton(window, "SetHorizontalGap");
            Assert.Equal(aligned, editor.History.CurrentId);
            canvas.FitAllArtboards();
            await Settle(canvas);
            Assert.True(Screenshots.Save(window, $"artboard-selection-{language}"));

            window.SelectTool(Tool.Move);
            await Settle(canvas);
            Assert.Equal(3, editor.SelectedArtboardCount);
            var title = At(1, 0, 0) + new Vector(10, -10);
            ShiftClick(title);
            Assert.Equal(2, editor.SelectedArtboardCount);
            ShiftClick(title);
            Assert.Equal(3, editor.SelectedArtboardCount);
            var before = editor.History.CurrentId;
            var start = At(0, 0, 0) + new Vector(10, -10);
            var end = start + (At(0, 9, 64) - At(0, 0, 0));
            var colors = editor.Artboards.Select(b => Sample(window, canvas, editor, b, 16, 20)).ToArray();
            window.MouseDown(start, MouseButton.Left, RawInputModifiers.Shift);
            window.MouseMove(end, RawInputModifiers.Shift | RawInputModifiers.LeftMouseButton);
            await Settle(canvas);
            Assert.Equal(new Vector(0, 64 * canvas.UnitsPerPixel), canvas.ArtboardPreviewOffset);
            Assert.Equal(before, editor.History.CurrentId);
            for (int i = 0; i < 3; i++)
            {
                Assert.NotEqual(colors[i], Sample(window, canvas, editor, Board(i), 16, 20));
                Assert.Equal(colors[i], Sample(window, canvas, editor, Board(i), 16, 84));
            }
            window.MouseUp(end, MouseButton.Left, RawInputModifiers.Shift);
            await Settle(canvas);
            Assert.All(editor.Artboards, b => Assert.Equal(40, b.Y));
            Assert.Equal(-300, Board(0).X);
            editor.Undo();
            await Settle(canvas);
            Assert.Equal(before, editor.History.CurrentId);
            Assert.All(editor.Artboards, b => Assert.Equal(-24, b.Y));
            window.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
            window.KeyRelease(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
            Pump();
            Assert.Equal(-290m, Field("ArtboardsX").Value);
            Field("ArtboardsX").Value = -300;
            Pump();
            Assert.Equal(new[] { -300, 0, 300 }, editor.Artboards.Select(b => b.X));
            Field("ObjectGap").Value = 16;
            ClickArtboardButton(window, "SetHorizontalGap");
            Assert.Equal(16, Board(1).X - Board(0).Bounds.Right);
            Assert.Equal(16, Board(2).X - Board(1).Bounds.Right);
            var click = At(1, 0, 0) + new Vector(10, -10);
            window.MouseDown(click, MouseButton.Left);
            window.MouseUp(click, MouseButton.Left);
            Assert.Equal(Board(1).Id, Assert.Single(editor.SelectedArtboards).Id);
            ShiftClick(At(0, 0, 0) + new Vector(10, -10));
            Assert.Equal(2, editor.SelectedArtboardCount);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Equal(Board(1).Id, Assert.Single(editor.SelectedArtboards).Id);
        }
        finally
        {
            editor.MarkEmbeddedSaved();
            window.Close();
            Locale.Language = previous.Language;
            app.ApplyTheme(previous.CurrentTheme, previous.CurrentAccent);
        }

    }

    [AvaloniaTheory]
    [InlineData(EditorTheme.Classic, "ru", 1480, false)]
    [InlineData(EditorTheme.LightNeutral, "en", 1040, true)]
    public async Task Alt_drag_previews_and_duplicates_every_selected_artboard(EditorTheme theme, string language, int width, bool lateAlt)
    {
        Settings.Persist = false;
        var app = Assert.IsType<App>(Application.Current);
        var previous = (app.CurrentTheme, app.CurrentAccent, Locale.Language);
        Locale.Language = language;
        var window = new MainWindow { Width = width, Height = 866 };
        var canvas = window.Canvas;
        var editor = PosterProject(language, aligned: true);
        app.ApplyTheme(theme, "blue");
        window.Show();
        try
        {
            window.AddSession(editor);
            window.SelectTool(lateAlt ? Tool.Move : Tool.Artboard);
            var originals = editor.Artboards.ToArray();
            editor.FocusArtboard(originals[2].Id);
            editor.FocusArtboard(originals[0].Id, true);
            editor.FocusArtboard(originals[1].Id, true);
            var history = editor.History.CurrentId;
            Pump();
            canvas.FitAllArtboards();
            canvas.ZoomTo(width > 1200 ? .8 : .68);
            await Settle(canvas);

            Point At(float x, float y) => canvas.TranslatePoint(canvas.ToScreen(new(x, y)), window)!.Value;
            var middle = At(-170, 180);
            var raised = At(-170, -20);
            window.MouseDown(middle, MouseButton.Middle);
            window.MouseMove(raised, RawInputModifiers.MiddleMouseButton);
            window.MouseUp(raised, MouseButton.Middle);
            await Settle(canvas);
            // Grab the middle board, which is not the active document.
            var start = lateAlt ? At(-300, 0) + new Vector(10, -10) : At(-170, 180);
            var end = start + (At(0, 400) - At(0, 0));
            var alt = RawInputModifiers.Alt;
            var colors = originals.Select(b => Sample(window, canvas, editor, b, 25, 99)).ToArray();
            for (int pass = 0; pass < 2; pass++)
            {
                var modifiers = lateAlt ? RawInputModifiers.None : alt;
                window.MouseMove(start, modifiers);
                window.MouseDown(start, MouseButton.Left, modifiers);
                window.MouseMove(end, modifiers | RawInputModifiers.LeftMouseButton);
                if (lateAlt) canvas.ModifierKeyChanged(Key.LeftAlt, KeyModifiers.None, true);
                Assert.Equal(SKRect.Create(-300, 400, 260, 360), canvas.ArtboardCopyPreviewBounds);
                Assert.Equal(history, editor.History.CurrentId);
                if (pass == 0)
                {
                    window.KeyPressQwerty(PhysicalKey.Escape, alt);
                    window.MouseUp(end, MouseButton.Left, alt);
                    await Settle(canvas);
                    Assert.Null(canvas.ArtboardCopyPreviewBounds);
                    Assert.Equal(3, editor.SelectedArtboardCount);
                    Assert.Equal(3, editor.Artboards.Count);
                }
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!canvas.ArtboardCopyPreviewReady) await Task.Delay(5, timeout.Token);
            await Settle(canvas);
            Assert.True(Screenshots.Save(window, $"artboard-group-alt-{language}"));
            var accent = Palette.Accent.Color;
            for (int i = 0; i < originals.Length; i++)
            {
                Assert.Equal(colors[i], Sample(window, canvas, editor, originals[i], 25, 99));
                var tint = Sample(window, canvas, editor, originals[i], 25, 499);
                Assert.InRange(Math.Abs(tint.Red - (colors[i].Red * 187 + accent.R * 68) / 255), 0, 3);
                Assert.InRange(Math.Abs(tint.Green - (colors[i].Green * 187 + accent.G * 68) / 255), 0, 3);
            }
            window.MouseUp(end, MouseButton.Left, alt);
            await Settle(canvas);
            Assert.Null(canvas.ArtboardCopyPreviewBounds);
            Assert.Equal(6, editor.Artboards.Count);
            Assert.Equal(editor.Artboards[4].Id, editor.ActiveArtboard!.Id);
            Assert.Equal(editor.Artboards.Skip(3), editor.SelectedArtboards);
            for (int i = 0; i < originals.Length; i++)
            {
                var copy = editor.Artboards[i + 3];
                Assert.Equal(originals[i].Bounds, editor.Artboards[i].Bounds);
                Assert.Equal(SKRectI.Create(originals[i].X, originals[i].Y + 400, 260, 360), copy.Bounds);
                Assert.Equal(colors[i], Sample(window, canvas, editor, copy, 25, 99));
            }
            Assert.True(Screenshots.Save(window, $"artboard-group-copied-{language}"));
            editor.Undo();
            Assert.Equal(3, editor.Artboards.Count);
            Assert.Equal(history, editor.History.CurrentId);
            editor.Redo();
            Assert.Equal(6, editor.Artboards.Count);
        }
        finally
        {
            editor.MarkEmbeddedSaved();
            window.Close();
            Locale.Language = previous.Language;
            app.ApplyTheme(previous.CurrentTheme, previous.CurrentAccent);
        }
    }

    private static EditorSession PosterProject(string language, bool aligned = false)
    {
        var names = language == "ru" ? new[] { "Рассвет", "Полдень", "Сумерки" } : ["Dawn", "Noon", "Dusk"];
        var editor = EditorSession.NewCanvas(260, 360);
        editor.Document.Layers.Add(Poster(0));
        editor.ConvertToArtboards(names[0], -300, 0);
        editor.AddArtboard(names[1], SKRectI.Create(aligned ? 0 : -12, aligned ? 0 : 36, 260, 360));
        editor.Document.Layers.Add(Poster(1));
        editor.AddArtboard(names[2], SKRectI.Create(300, aligned ? 0 : -24, 260, 360));
        editor.Document.Layers.Add(Poster(2));
        return editor;

        Layer Poster(int index)
        {
            var pixels = Pixels.NewColor(260, 360);
            using var art = new SKCanvas(pixels);
            using var paint = new SKPaint { IsAntialias = true };
            string[][] palettes =
            [
                ["FFDFB0", "FF7549", "F8AB67", "EA7149", "AF3F34", "632936"],
                ["B4E0E0", "FFF4BF", "74C7C3", "319D9C", "186472", "10394B"],
                ["454579", "FFD790", "9382BB", "6F5CA3", "383262", "1C1E40"]
            ];
            SKColor Color(int i) => SKColor.Parse(palettes[index][i]);
            art.Clear(Color(0));
            paint.Color = Color(1);
            art.DrawCircle(178 - index * 45, 144 - index * 10, 45, paint);
            if (index == 2)
            {
                paint.Color = Color(0);
                art.DrawCircle(105, 113, 39, paint);
                paint.Color = Color(1);
                for (int i = 0; i < 16; i++) art.DrawCircle(28 + i * 61 % 207, 85 + i * 37 % 70, i % 3 == 0 ? 1.4f : .7f, paint);
            }
            for (int ridge = 0; ridge < 4; ridge++)
            {
                paint.Color = Color(2 + ridge);
                using var path = new SKPath();
                path.MoveTo(-1, 361);
                for (int x = -1; x <= 261; x++)
                {
                    double phase = ridge * 2.4 + index * 1.7;
                    path.LineTo(x, (float)(181 + ridge * 38 + 28 * Math.Sin(x / 64d + phase) +
                        9 * Math.Sin(x / 29d + phase) + 1.4 * Math.Sin(x / 3.4 + phase)));
                }
                path.LineTo(261, 361);
                path.Close();
                art.DrawPath(path, paint);
            }
            using var face = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold);
            using var font = new SKFont(face, 32);
            paint.Color = index == 2 ? Color(1) : Color(5);
            art.DrawText(names[index], 20, 59, SKTextAlign.Left, font, paint);
            paint.Color = SKColors.FloralWhite;
            font.Size = 12;
            art.DrawText($"0{index + 1}   /   03", 21, 337, SKTextAlign.Left, font, paint);
            art.DrawText(new[] { "06:00", "12:00", "21:00" }[index], 239, 337, SKTextAlign.Right, font, paint);
            return Layer.Raster(language == "ru" ? "Пейзаж" : "Landscape", pixels);
        }
    }
}
