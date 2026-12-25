using System.Reflection;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Layka.App.Controls;
using Layka.Editing;
using Layka.IO;
using SkiaSharp;

namespace Layka.App.Tests;

public partial class CanvasFrameSchedulerTests
{
    [AvaloniaFact]
    public async Task Svg_zoom_uses_device_pixels_and_returns_to_document_pixels_on_bitmap_tabs()
    {
        Settings.Persist = false;
        var window = new MainWindow { Width = 1024, Height = 720 };
        window.Show();
        try
        {
            using var source = new MemoryStream("""
                <svg xmlns="http://www.w3.org/2000/svg" width="32" height="32">
                  <circle cx="16" cy="16" r="13.2" fill="blue"/>
                  <text x="7" y="18" font-size="6" fill="white">abc</text>
                </svg>
                """u8.ToArray());
            var session = new EditorSession(SvgImporter.ReadVectors(source)!);
            window.AddSession(session);
            var key = typeof(CanvasView).GetField("viewKey", BindingFlags.Instance | BindingFlags.NonPublic)!;
            float Scale() => (((float, SKPoint, int, int))key.GetValue(window.Canvas)!).Item1;
            foreach (var zoom in new[] { 1f / 3, 2f / 3, 1.25f, 1.5f, 2f, 2.5f, 10f, 16f })
            {
                window.Canvas.ZoomTo(zoom);
                await Ready(window.Canvas);
                Assert.Equal(zoom, Scale());
                Matches(window.Canvas, session);
            }
            foreach (var dpi in new[] { 1.25, 1.5, 2.0, 1.0 })
            {
                window.SetRenderScaling(dpi);
                Pump();
                window.Canvas.ZoomTo(1.25);
                await Ready(window.Canvas);
                Assert.Equal(dpi, window.RenderScaling);
                Assert.Equal(1.25f, Scale());
                Matches(window.Canvas, session);
            }
            window.Canvas.ZoomTo(16);
            foreach (var mode in new[] { CanvasPreviewMode.Pixel, CanvasPreviewMode.Vector, CanvasPreviewMode.Automatic })
            {
                window.Canvas.PreviewMode = mode;
                await Ready(window.Canvas);
                Assert.Equal(mode == CanvasPreviewMode.Pixel ? 1f : 16f, Scale());
                Matches(window.Canvas, session);
            }
            var raster = EditorSession.NewCanvas(32, 32, SKColors.Blue);
            window.AddSession(raster);
            window.Canvas.ZoomTo(10);
            await Ready(window.Canvas);
            Assert.Equal(1, Scale());
        }
        finally
        {
            foreach (var session in window.Sessions) session.MarkSaved("svg-view.lk", session.History.CurrentId);
            window.Close();
            Pump();
        }
    }
}
