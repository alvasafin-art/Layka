using System.Text;
using Layka.App;
using Layka.Model;

namespace Layka.App.Tests;

public class IllustratorArtworkTests
{
    [Fact]
    public void Clipboard_artboard_keeps_contours_clipping_and_referenced_gradients()
    {
        const string svg = """
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" viewBox="0 0 100 50">
              <defs>
                <style>.art {clip-path:url(#crop)} .artwork {stroke-miterlimit:10;stroke:black;stroke-width:2px;fill:url(#синий)}</style>
                <clipPath id="crop"><rect width="95" height="42"/></clipPath>
                <linearGradient id="base" x1="0" x2="100" y1="0" y2="0" gradientUnits="userSpaceOnUse">
                  <stop offset="0" stop-color="#77acdc"/><stop offset="1" stop-color="#000"/>
                </linearGradient>
                <linearGradient id="синий" x1="10" xlink:href="#base"/>
              </defs>
              <g class="art"><path class="artwork" d="M0 0H100V50H0Z"/></g>
            </svg>
            """;
        var doc = MainWindow.ClipboardSvg(Encoding.UTF8.GetBytes(svg + "\0\0"), long.MaxValue);
        Assert.NotNull(doc);
        var layer = Assert.Single(doc.AllLayers(), l => l.Shape != null);
        Assert.NotNull(layer.Shape!.FillGradient);
        Assert.NotNull(layer.VectorMask);
        using var result = Rendering.DocumentRenderer.Flatten(doc);
        Assert.Equal(0, result.GetPixel(97, 20).Alpha);
        Assert.True(result.GetPixel(20, 20).Blue > result.GetPixel(80, 20).Blue);
    }
}
