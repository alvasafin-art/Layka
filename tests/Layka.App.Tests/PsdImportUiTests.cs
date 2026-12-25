using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.App.Dialogs;
using Layka.Core.Tests;
using Layka.Editing;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Tests;

public class PsdImportUiTests
{
    private static SKBitmap Solid(int width, int height, SKColor color)
    {
        var bitmap = Pixels.NewColor(width, height);
        bitmap.Erase(color);
        return bitmap;
    }

    private static async Task Pump(Func<bool> until)
    {
        for (var i = 0; i < 400 && !until(); i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Opening_a_photoshop_file_reports_its_conversions_and_cancel_applies_nothing()
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        var writer = new PsdWriter { Width = 300, Height = 200 };
        writer.Layers.Add(new PsdWriterLayer { Name = "Background", Image = Solid(300, 200, new SKColor(0xF2, 0xE8, 0xD5)) });
        writer.Layers.Add(new PsdWriterLayer { Name = "Headline", Image = Solid(180, 40, new SKColor(0x20, 0x30, 0x50)), Left = 30, Top = 30 }.With("TySh", new byte[16]));
        writer.Layers.Add(new PsdWriterLayer { Name = "Badge", Image = Solid(60, 60, new SKColor(0xD0, 0x40, 0x30)), Left = 200, Top = 100, Blend = "xxxx" }.With("lfx2", new byte[16]));
        var path = Path.Combine(Path.GetTempPath(), "layka-psd-" + Guid.NewGuid().ToString("N") + ".psd");
        File.WriteAllBytes(path, writer.Build());
        try
        {
            var opening = window.OpenPaths([path]);
            await Pump(() => window.OwnedWindows.Count > 0);
            var dialog = Assert.Single(window.OwnedWindows);
            Assert.Equal("Open " + Path.GetFileName(path) + "?", dialog.Title);
            var text = string.Join("\n", dialog.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            Assert.Contains("Headline", text);
            Assert.Contains("retyped", text);
            Assert.Contains("xxxx", text);
            Assert.Contains("effects", text);
            Screenshots.Save(dialog, "40-psd-conversions");

            // Cancel: nothing opens.
            dialog.Close(false);
            await Pump(() => opening.IsCompleted);
            Assert.Null(window.Session);

            // Import: the file becomes a document with its layers, folders and report honoured.
            opening = window.OpenPaths([path]);
            await Pump(() => window.OwnedWindows.Count > 0);
            Assert.Single(window.OwnedWindows).Close(true);
            await Pump(() => opening.IsCompleted);
            var session = window.Session!;
            Assert.Equal(Path.GetFileNameWithoutExtension(path), session.Title);
            Assert.Equal(["Background", "Headline", "Badge"], session.Document.Layers.Select(l => l.Name));
            Assert.Equal((300, 200), (session.Document.Width, session.Document.Height));
            Screenshots.Save(window, "41-psd-opened");

            // Placed into that document, a second copy arrives inside a folder named after the file.
            opening = window.PlacePaths([path], new SKPoint(150, 100));
            await Pump(() => window.OwnedWindows.Count > 0);
            Assert.Single(window.OwnedWindows).Close(true);
            await Pump(() => opening.IsCompleted);
            var folder = session.ActiveLayer!;
            Assert.True(folder.IsGroup);
            Assert.Equal(Path.GetFileNameWithoutExtension(path), folder.Name);
            Assert.Equal(3, folder.Children.Count);
            Assert.Equal("Import Photoshop File", session.History.UndoName);
        }
        finally { TempFiles.Delete(path); }
    }

    [AvaloniaFact]
    public async Task Opening_pdf_asks_for_page_and_import_mode_before_opening_the_chosen_page()
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        var path = Path.Combine(Path.GetTempPath(), $"layka-pdf-{Guid.NewGuid():N}.pdf");
        using (var pdf = SKDocument.CreatePdf(path))
        {
            pdf.BeginPage(60, 45);
            pdf.EndPage();
            pdf.BeginPage(42, 30);
            pdf.EndPage();
            pdf.Close();
        }
        try
        {
            var open = window.OpenPath(path);
            await Pump(() => window.OwnedWindows.Count > 0);
            var dialog = Assert.Single(window.OwnedWindows);
            Assert.Equal("Import PDF", dialog.Title);
            Assert.Null(window.Session);
            var pages = Assert.Single(dialog.GetVisualDescendants().OfType<ListBox>());
            Assert.Equal(2, pages.ItemCount);
            pages.SelectedIndex = 1;
            var mode = Assert.Single(dialog.GetVisualDescendants().OfType<ComboBox>());
            Assert.Equal(2, mode.ItemCount);
            mode.SelectedIndex = 0;
            dialog.Close(true);
            await Pump(() => open.IsCompleted);
            var session = Assert.IsType<Layka.Editing.EditorSession>(await open);
            Assert.Equal((84, 60), (session.Document.Width, session.Document.Height));
        }
        finally { TempFiles.Delete(path); }
    }

    [AvaloniaFact]
    public async Task All_pdf_pages_import_while_arrows_move_only_the_preview_selection()
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        var path = Path.Combine(Path.GetTempPath(), $"layka-pdf-{Guid.NewGuid():N}.pdf");
        using (var pdf = SKDocument.CreatePdf(path))
        {
            foreach (var width in new[] { 60, 42, 90 })
            {
                pdf.BeginPage(width, 45);
                pdf.EndPage();
            }
            pdf.Close();
        }
        try
        {
            var opening = PdfImportDialog.Show(window, path, 3);
            await Pump(() => window.OwnedWindows.Count > 0);
            var dialog = Assert.Single(window.OwnedWindows);
            var pages = Assert.Single(dialog.GetVisualDescendants().OfType<ListBox>());
            var allPages = Assert.Single(dialog.GetVisualDescendants().OfType<ToggleButton>(), item => item.Name == "PdfAllPages");
            var resolution = Assert.Single(dialog.GetVisualDescendants().OfType<TextBlock>(), item => item.Name == "PdfOutputResolution");
            await Pump(() => resolution.Text?.StartsWith("120 × 90", StringComparison.Ordinal) == true);
            var center = allPages.TranslatePoint(new Rect(allPages.Bounds.Size).Center, dialog)!.Value;
            void ToggleAll()
            {
                dialog.MouseDown(center, MouseButton.Left);
                dialog.MouseUp(center, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }
            pages.SelectedItems!.Add(1);
            await Pump(() => resolution.Text?.StartsWith("84 × 90", StringComparison.Ordinal) == true);
            ToggleAll();
            Assert.True(allPages.IsChecked);
            Assert.Equal(1, Assert.Single(pages.SelectedItems));
            Assert.True(allPages.Focus());
            dialog.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            await Pump(() => resolution.Text?.StartsWith("180 × 90", StringComparison.Ordinal) == true);
            Assert.StartsWith("180 × 90", resolution.Text);
            Assert.Equal(2, Assert.Single(pages.SelectedItems));

            ToggleAll();
            Assert.False(allPages.IsChecked);
            Assert.Equal(2, Assert.Single(pages.SelectedItems));
            ToggleAll();
            Assert.True(allPages.IsChecked);
            dialog.Close(true);
            var options = Assert.IsType<PdfImportOptions>(await opening);
            Assert.Equal([0, 1, 2], options.Pages);
        }
        finally
        {
            foreach (var dialog in window.OwnedWindows.ToArray()) dialog.Close(false);
            window.Close();
            TempFiles.Delete(path);
        }
    }

    [AvaloniaFact]
    public async Task Svg_paths_can_be_edited_with_the_pen_immediately_after_open()
    {
        var language = Locale.Language;
        Locale.Language = "ru";
        var window = new MainWindow { Width = 1280, Height = 800 };
        var directory = Directory.CreateTempSubdirectory("layka-svg-");
        var path = Path.Combine(directory.FullName, "Закат.svg");
        try
        {
            window.Settings.CheckForUpdates = false;
            window.Show();
            File.WriteAllText(path, """
                <svg xmlns="http://www.w3.org/2000/svg" width="640" height="400" viewBox="0 0 320 200">
                  <style>
                    :root { --land: #302e56 }
                    .valley { fill: var(--land); shape-rendering: geometricPrecision }
                    #Солнце { fill: #fff0bd }
                  </style>
                  <defs><linearGradient id="sky" x2="0" y2="100%">
                    <stop stop-color="#918fc2"/><stop offset=".65" stop-color="#ffb287"/><stop offset="1" stop-color="#ffe6af"/>
                  </linearGradient></defs>
                  <rect id="Небо" width="320" height="200" fill="url(#sky)"/>
                  <circle id="Солнце" cx="205" cy="91" r="46"/>
                  <path id="Горы" d="M0 95L53 57L78 82L96 69L158 120L192 101L206 110L268 62L320 83V200H0Z" fill="#8b587e"/>
                  <path id="Холмы" d="M0 116Q45 93 94 122T190 128T320 98V200H0Z" fill="#594975"/>
                  <path id="Долина" d="M0 124C60 114 86 164 153 154S241 101 320 130V200H0Z" class="valley"/>
                </svg>
                """);
            await window.OpenPaths([path]);
            var session = window.Session!;
            Assert.Equal(5, session.Document.Layers.Count);
            Assert.All(session.Document.Layers, l => Assert.NotNull(l.Shape?.Path));
            Assert.Equal(0xfffff0bdu, session.Document.Layers[1].Shape!.Fill);
            Assert.Equal(0xff302e56u, session.Document.Layers[4].Shape!.Fill);
            window.SelectTool(Tool.Pen);
            Dispatcher.UIThread.RunJobs();
            var move = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PenModeMove");
            var button = move.TranslatePoint(new Point(move.Bounds.Width / 2, move.Bounds.Height / 2), window)!.Value;
            window.MouseDown(button, MouseButton.Left);
            window.MouseUp(button, MouseButton.Left);
            Point At(float x, float y) => window.Canvas.TranslatePoint(window.Canvas.ToScreen(new SKPoint(x, y)), window)!.Value;
            var before = session.ActiveLayer!.Shape!.Path!;
            window.MouseDown(At(306, 308), MouseButton.Left);
            window.MouseMove(At(330, 335), RawInputModifiers.LeftMouseButton);
            window.MouseUp(At(330, 335), MouseButton.Left);
            Assert.NotEqual(before, session.ActiveLayer!.Shape!.Path);
            Assert.True(Screenshots.Save(window, "svg-editable-paths"));
            session.Undo();
            Assert.Equal(before, session.ActiveLayer!.Shape!.Path);
        }
        finally
        {
            Locale.Language = language;
            window.Close();
            TempFiles.Delete(path);
            directory.Delete();
        }
    }

    [AvaloniaFact]
    public async Task Svg_open_and_place_keep_the_original_and_editable_geometry_when_a_filter_is_unsupported()
    {
        var window = new MainWindow { Width = 1024, Height = 720 };
        window.Show();
        var path = Path.Combine(Path.GetTempPath(), $"layka-{Guid.NewGuid():N}.svg");
        File.WriteAllText(path, """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 160 100">
              <defs><filter id="complex"><feConvolveMatrix order="3" kernelMatrix="0 1 0 1 -4 1 0 1 0"/></filter></defs>
              <g filter="url(#complex)"><circle cx="42" cy="40" r="30" fill="red"/></g>
              <line x1="10" x2="150" y1="80" y2="80" stroke="black"/>
            </svg>
            """);
        try
        {
            var source = File.ReadAllBytes(path);
            var opening = window.OpenPaths([path]);
            await Pump(() => opening.IsCompleted);
            Assert.True(opening.IsCompletedSuccessfully);
            var session = window.Session!;
            Assert.Equal(2, session.Document.AllLayers().Count(l => l.Shape?.Path != null));
            Assert.All(session.Document.Layers, l => Assert.Equal(source, l.OriginalSvg.ToArray()));
            var placing = window.PlacePaths([path], null);
            await Pump(() => placing.IsCompleted);
            Assert.True(placing.IsCompletedSuccessfully);
            Assert.Equal(source, session.ActiveLayer!.OriginalSvg.ToArray());
            Assert.Equal(4, session.Document.AllLayers().Count(l => l.Shape?.Path != null));
            Assert.All(session.Document.AllLayers(), l => Assert.True(l.IsGroup || l.Shape != null));
            using var project = new MemoryStream();
            Layka.IO.ProjectFile.Write(session.Document, project);
            project.Position = 0;
            Assert.Equal(source, Layka.IO.ProjectFile.Read(project).ActiveLayer!.OriginalSvg.ToArray());
            session.Undo();
            Assert.Equal(2, session.Document.Layers.Count);
        }
        finally { TempFiles.Delete(path); }
    }

    /// <summary>Opened, an SVG becomes a document at the size it declares; placed, it is drawn to fit the canvas.</summary>
    [AvaloniaFact]
    public async Task An_svg_opens_at_its_declared_size_and_is_placed_fitted_to_the_canvas()
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        var path = Path.Combine(Path.GetTempPath(), "layka-" + Guid.NewGuid().ToString("N") + ".svg");
        File.WriteAllText(path, "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"100\" height=\"50\"><circle cx=\"50\" cy=\"25\" r=\"20\" fill=\"#ff0000\"/></svg>");
        try
        {
            var opening = window.OpenPaths([path]);
            await Pump(() => opening.IsCompleted);
            var session = window.Session!;
            Assert.Equal((100, 50), (session.Document.Width, session.Document.Height));
            var opened = Assert.Single(session.Document.Layers);
            Assert.NotNull(opened.Shape?.Path);
            Assert.Null(opened.SmartObject);

            var placing = window.PlacePaths([path], null);
            await Pump(() => placing.IsCompleted);
            var placed = session.ActiveLayer!;
            Assert.Equal(2, session.Document.Layers.Count);
            Assert.Equal(opened.Transform, placed.Transform);
            Assert.Equal("Import SVG", session.History.UndoName);
            Assert.NotNull(placed.Shape?.Path);
            Assert.Null(placed.SmartObject);
            session.Undo();
            Assert.Single(session.Document.Layers);

            // On a larger canvas the placed copy is rendered from editable paths at the fitted size.
            var large = Layka.Editing.EditorSession.NewCanvas(800, 600, SKColors.White);
            window.AddSession(large);
            placing = window.PlacePaths([path], new SKPoint(400, 300));
            await Pump(() => placing.IsCompleted);
            var fitted = large.ActiveLayer!;
            Assert.Equal((336, 336), (fitted.Pixels!.Width, fitted.Pixels.Height));
            Assert.Equal((400f, 300f), (fitted.Bounds.MidX, fitted.Bounds.MidY));
            Assert.NotNull(fitted.Shape?.Path);
            using var frame = DocumentRenderer.Flatten(large.Document);
            Assert.Equal(SKColors.Red, frame.GetPixel(559, 300));
            Assert.Equal(SKColors.White, frame.GetPixel(561, 300));

            var tools = new Mcp.LaykaTools(window);
            await tools.PlaceImage(path, x: 200, y: 240, fit: false, scale: 2);
            Assert.NotNull(large.ActiveLayer!.Shape?.Path);
            Assert.Equal((200f, 240f), (large.ActiveLayer.Bounds.MidX, large.ActiveLayer.Bounds.MidY));
            Assert.Equal(84, large.ActiveLayer.Pixels!.Width);
        }
        finally { TempFiles.Delete(path); }
    }
}
