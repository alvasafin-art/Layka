using System.Text;
using System.Xml.Linq;
using Layka.IO;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Tests;

/// <summary>
/// The real branch rasterizer: the bundled ImageMagick draws only the filtered element, leaves its
/// pixel position and opacity intact, and every other SVG element stays an editable vector layer.
/// </summary>
public class SvgRasterBranchTests
{
    [Fact]
    public void Bundled_imagemagick_rasterizes_only_the_unsupported_branch()
    {
        Assert.NotNull(BundledImageMagick.TryLoad());
        Assert.True(Layka.IO.ImageMagick.IsAvailable);
        var path = Path.Combine(Path.GetTempPath(), $"layka-svg-branch-{Guid.NewGuid():N}.svg");
        File.WriteAllText(path, """
            <svg xmlns="http://www.w3.org/2000/svg" width="100" height="100" viewBox="0 0 100 100">
              <defs><filter id="blur"><feComponentTransfer/><feGaussianBlur stdDeviation="2 3"/></filter></defs>
              <path id="plain" d="M10 10h20v20h-20z" fill="#00c000"/>
              <rect id="special" x="60" y="20" width="30" height="20" fill="#ff0000" filter="url(#blur)" opacity=".5"/>
              <circle id="plain-two" cx="30" cy="75" r="10" fill="#0000ff"/>
            </svg>
            """);
        try
        {
            var doc = SvgImporter.LoadSmartObject(path, out var fallback, long.MaxValue);
            Assert.False(fallback);
            var layers = doc.AllLayers().ToArray();
            Assert.Contains(layers, l => l.Name == "plain" && l.Shape != null);
            Assert.Contains(layers, l => l.Name == "plain-two" && l.Shape != null);
            var raster = Assert.Single(layers, l => l.Pixels != null && l.Shape == null && l.Text == null);
            Assert.Equal("special", raster.Name);
            Assert.Equal(0.5, raster.Opacity, 3);
            Assert.True(raster.Bounds.Contains(75, 30));
            Assert.True(raster.Bounds.Width < 100 && raster.Bounds.Height < 100);
            using var image = DocumentRenderer.Flatten(doc);
            Assert.Equal(new SKColor(0, 0xc0, 0), image.GetPixel(20, 20));
            Assert.Equal(SKColors.Blue, image.GetPixel(30, 75));
            var blurred = image.GetPixel(75, 30);
            Assert.True(blurred.Red > blurred.Green + 80);
            Assert.InRange(blurred.Alpha, 80, 160);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Bundled_imagemagick_rasterizes_a_filtered_group_with_its_children()
    {
        Assert.NotNull(BundledImageMagick.TryLoad());
        var path = Path.Combine(Path.GetTempPath(), $"layka-svg-group-branch-{Guid.NewGuid():N}.svg");
        File.WriteAllText(path, """
            <svg xmlns="http://www.w3.org/2000/svg" width="100" height="100" viewBox="0 0 100 100">
              <defs><filter id="blur"><feComponentTransfer/><feGaussianBlur stdDeviation="1.5 2"/></filter></defs>
              <path id="plain" d="M10 85h20v15h-20z" fill="#00c000"/>
              <g id="soft-group" filter="url(#blur)" opacity=".6">
                <rect id="inside-a" x="40" y="20" width="20" height="20" fill="#ff0000"/>
                <circle id="inside-b" cx="75" cy="30" r="10" fill="#0000ff"/>
              </g>
            </svg>
            """);
        try
        {
            var doc = SvgImporter.LoadSmartObject(path, out var fallback, long.MaxValue);
            Assert.False(fallback);
            var layers = doc.AllLayers().ToArray();
            Assert.Contains(layers, l => l.Name == "plain" && l.Shape != null);
            var branch = Assert.Single(layers, l => l.Name == "soft-group" && l.Pixels != null && l.Shape == null);
            Assert.Equal(0.6, branch.Opacity, 3);
            Assert.True(branch.Bounds.Contains(50, 30));
            Assert.True(branch.Bounds.Contains(75, 30));
            using var image = DocumentRenderer.Flatten(doc);
            Assert.Equal(new SKColor(0, 0xc0, 0), image.GetPixel(20, 92));
            Assert.True(image.GetPixel(50, 30).Red > image.GetPixel(50, 30).Green + 60);
            Assert.True(image.GetPixel(75, 30).Blue > image.GetPixel(75, 30).Red + 60);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Opaque_mask_imports_as_an_editable_vector_without_imagemagick()
    {
        var path = Path.Combine(Path.GetTempPath(), $"layka-svg-mask-branch-{Guid.NewGuid():N}.svg");
        File.WriteAllText(path, """
            <svg xmlns="http://www.w3.org/2000/svg" width="100" height="100" viewBox="0 0 100 100">
              <defs><mask id="left-half"><rect x="60" y="20" width="15" height="20" fill="#ffffff"/></mask></defs>
              <path id="plain" d="M10 10h20v20h-20z" fill="#00c000"/>
              <rect id="masked" x="60" y="20" width="30" height="20" fill="#ff0000" mask="url(#left-half)"/>
            </svg>
            """);
        try
        {
            var doc = SvgImporter.LoadSmartObject(path, out var fallback, long.MaxValue);
            Assert.False(fallback);
            var layers = doc.AllLayers().ToArray();
            Assert.Contains(layers, l => l.Name == "plain" && l.Shape != null);
            var masked = Assert.Single(layers, l => l.Name == "masked");
            Assert.NotNull(masked.Shape);
            Assert.NotNull(masked.VectorMask);
            Assert.True(masked.Bounds.Contains(67, 30));
            using var image = DocumentRenderer.Flatten(doc);
            Assert.Equal(new SKColor(0, 0xc0, 0), image.GetPixel(20, 20));
            var visible = image.GetPixel(67, 30);
            Assert.True(visible.Red > 220 && visible.Green < 40);
            Assert.Equal(0, image.GetPixel(85, 30).Alpha);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Foreign_object_branch_passes_inline_html_css_to_the_rasterizer()
    {
        string? captured = null;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes("""
            <svg xmlns="http://www.w3.org/2000/svg" width="120" height="80">
              <rect id="plain" x="4" y="4" width="16" height="16" fill="#00c000"/>
              <foreignObject id="html-card" x="30" y="10" width="64" height="40">
                <div xmlns="http://www.w3.org/1999/xhtml" class="label" style="color: red; font-weight: bold">Hello</div>
                <style>.label { color: red; }</style>
              </foreignObject>
            </svg>
            """));
        var doc = Assert.IsType<Document>(SvgImporter.ReadVectors(input, rasterizer: (svg, scale) =>
        {
            captured = svg;
            using var pixels = Pixels.NewColor(64, 40);
            pixels.Erase(SKColors.Red);
            return ImageFiles.Encode(pixels, ExportFormat.Png);
        }));
        Assert.NotNull(captured);
        var fragment = XDocument.Parse(captured);
        var html = Assert.Single(fragment.Descendants(), element => element.Name.LocalName == "div");
        Assert.Equal("color: red; font-weight: bold", html.Attribute("style")?.Value);
        var style = Assert.Single(fragment.Descendants(), element => element.Name.LocalName == "style");
        Assert.Contains(".label { color: red; }", style.Value);
        Assert.Contains(doc.AllLayers(), layer => layer.Name == "plain" && layer.Shape != null);
        Assert.Contains(doc.AllLayers(), layer => layer.Name == "html-card" && layer.Pixels != null && layer.Shape == null);
    }
}
