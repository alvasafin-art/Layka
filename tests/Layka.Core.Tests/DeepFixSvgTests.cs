using System.Text;
using Layka.Editing;
using Layka.IO;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Core.Tests;

public class DeepFixSvgTests
{
    [Fact]
    public void Export_preserves_paths_in_svg_and_real_content_outside_the_trim_box()
    {
        var doc = Import("<rect width='100%' height='100%' fill='red'/>");
        doc.ColorMode = CanvasColorMode.CMYK;
        doc.Resolution = 254;
        doc.Layout = doc.Layout with { BleedMm = 1 };
        var layer = doc.Layers.First();
        layer.Transform = layer.Transform.Translated(-6, 0);
        var options = new RasterExportOptions(ExportFormat.Svg, doc.Width + 20, doc.Height + 20,
            90, ExportBackground.Transparent, true, true) { IncludeBleed = true };
        using var bitmap = options.RenderBleed(doc)!;
        Assert.Equal(doc.Width + 20, bitmap.Width);
        Assert.Equal(SKColors.Red, bitmap.GetPixel(7, 15));
        Assert.Equal(0, bitmap.GetPixel(2, 15).Alpha);
        var svg = Encoding.UTF8.GetString(PageExport.Encode(bitmap, ExportFormat.Svg, 254, doc, options));
        Assert.Contains("<path", svg);
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(PageExport.Encode(bitmap, ExportFormat.Pdf, 254, doc, options), 0, 5));
        doc.ColorMode = CanvasColorMode.RGB;
        Assert.Null(options.RenderBleed(doc));
        Assert.Contains("image/png", Encoding.UTF8.GetString(ImageFiles.Encode(bitmap, ExportFormat.Svg)));
    }

    [Theory]
    [InlineData("100%", "100%", "letter-spacing='4px'")]
    [InlineData("120px", "80px", "style='letter-spacing:0.25em'")]
    public void Background_and_tracking_survive_svg_import_and_save(string width, string height, string spacing)
    {
        using var svg = new MemoryStream(Encoding.UTF8.GetBytes($"""
            <svg width="240" height="160" viewBox="0 0 120 80">
                <rect width="{width}" height="{height}" fill="#ff0000"/>
                <circle cx="50%" cy="50%" r="15" fill="blue"/>
                <g {spacing}><text x="2" y="20" font-size="16">Layka</text></g>
            </svg>
            """));
        var doc = Assert.IsType<Document>(SvgImporter.ReadVectors(svg));
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".lk");
        try
        {
            ProjectFile.Save(doc, path);
            var roundtrip = ProjectFile.Load(path);
            using var image = DocumentRenderer.Flatten(roundtrip);
            Assert.Equal(SKColors.Red, image.GetPixel(234, 154));
            Assert.Equal(SKColors.Blue, image.GetPixel(120, 80));
            Assert.Equal(4, roundtrip.AllLayers().Single(l => l.Text != null).Text!.Tracking, 4);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Icon_strokes_and_class_paints_remain_editable_after_placing_and_reopening()
    {
        using var svg = new MemoryStream(Encoding.UTF8.GetBytes("""
            <svg width="100%" height="100%" viewBox="0 0 24 24" color="#114477">
              <style>/* artwork */ .st0,.st1 { fill:none;stroke:currentColor;stroke-width:2;stroke-linejoin:round }</style>
              <g id="icon" transform="translate(2 1)">
                <path id="outline" class="st0" stroke-linecap="round" d="M2 10 L8 16 L18 6"/>
                <rect id="dot" class="st1" style="fill:rgb(255, 0, 0);stroke:none;" x="9" y="4" width="2" height="2"/>
              </g>
              <circle cx="12" cy="21" r="1" fill="#009944"/>
            </svg>
            """));
        var artwork = Assert.IsType<Document>(SvgImporter.ReadVectors(svg, 1000000, new SKSizeI(240, 300)));
        var session = EditorSession.NewCanvas(600, 500);
        var root = session.PlaceSvg(artwork, "Check", new SKPoint(200, 150));
        Assert.True(root.IsGroup);
        Assert.Equal("icon", root.Children[0].Name);
        var outline = root.Children[0].Children[0];
        Assert.Equal(StrokeJoin.Round, outline.Shape!.StrokeOptions!.Join);
        Assert.Equal(StrokeCap.Round, outline.Shape.StrokeOptions.Cap);
        Assert.Equal(20, outline.Shape.StrokeWidth);
        using var frame = DocumentRenderer.Flatten(session.Document);
        Assert.Equal(new SKColor(0x11, 0x44, 0x77), frame.GetPixel(180, 200));
        Assert.Equal(SKColors.Red, frame.GetPixel(200, 90));
        var path = EditorSession.EditableShapePath(outline)!;
        var nodes = path.Nodes.ToArray();
        nodes[1] = BezierNode.Corner(.5, .45);
        session.Begin("Edit path");
        session.PreviewVectorPath(outline, path with { Nodes = nodes }, mask: false);
        session.CommitPathPreview();
        using var data = new MemoryStream();
        ProjectFile.Write(session.Document, data);
        data.Position = 0;
        var loaded = ProjectFile.Read(data);
        var edited = loaded.AllLayers().Single(l => l.Name == "outline");
        Assert.Equal(.45, edited.Shape!.Path!.Nodes[1].Y, 5);
        Assert.Equal(StrokeJoin.Round, edited.Shape.StrokeOptions!.Join);
        Assert.Equal(3, loaded.AllLayers().Count(l => l.Shape?.Path != null));
        session.Undo();
        session.Undo();
        Assert.Single(session.Document.Layers);
    }

    [Fact]
    public void Linked_svg_uses_the_vector_reader_and_preserves_gradient_stops()
    {
        var path = Path.Combine(Path.GetTempPath(), $"layka-{Guid.NewGuid():N}.svg");
        try
        {
            File.WriteAllText(path, """
                <svg xmlns="http://www.w3.org/2000/svg" width="72pt" height="36pt" viewBox="0 0 24 12">
                  <defs><linearGradient id="shade"><stop style="stop-color:red"/><stop offset="1" style="stop-color:blue"/></linearGradient></defs>
                  <rect width="24" height="12" fill="url(#shade)"/>
                </svg>
                """);
            using var linked = LinkedSmartObjectFile.Load(path);
            Assert.Equal((96, 48), (linked.Document.Width, linked.Document.Height));
            var shape = Assert.Single(linked.Document.Layers).Shape;
            Assert.NotNull(shape?.FillGradient);
            Assert.NotNull(shape.Path);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Unsupported_appearance_is_not_silently_dropped_and_scaled_layers_obey_the_budget()
    {
        using var filter = new MemoryStream("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'><defs><filter id='blur'><feConvolveMatrix order='3' kernelMatrix='0 1 0 1 -4 1 0 1 0'/><feGaussianBlur stdDeviation='2 4'/></filter></defs><rect width='16' height='16' filter='url(#blur)'/></svg>"u8.ToArray());
        Assert.Null(SvgImporter.ReadVectors(filter));
        using var large = new MemoryStream("<svg viewBox='0 0 16 16'><rect width='16' height='16'/></svg>"u8.ToArray());
        Assert.Throws<InvalidDataException>(() => SvgImporter.ReadVectors(large, 30000, new SKSizeI(160, 160)));
    }

    private static Document Import(string shape)
    {
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(
            $"<svg xmlns='http://www.w3.org/2000/svg' width='32' height='32'>{shape}</svg>"));
        return Assert.IsType<Document>(SvgImporter.ReadVectors(source));
    }

    [Theory]
    [InlineData("#ff000080", "1", 128)]
    [InlineData("#F008", "1", 136)]
    [InlineData("#Ff000080", ".5", 64)]
    [InlineData("#ff0000", "1", 255)]
    [InlineData("#f00", "1", 255)]
    public void CssAlphaIsLastAndMultipliesPaintOpacity(string fill, string opacity, int alpha)
    {
        var document = Import($"<rect width='20' height='20' fill='{fill}' fill-opacity='{opacity}'/>");
        using var image = DocumentRenderer.Flatten(document);
        Assert.Equal(new SKColor(255, 0, 0, (byte)alpha), image.GetPixel(10, 10));
    }

    [Theory]
    [InlineData("M4 4 H14 V14 Z M18 4 H28 V14")]
    [InlineData("M18 4 H28 V14 M4 4 H14 V14 Z")]
    public void MixedStrokeRetainsEachContoursClosure(string path)
    {
        var document = Import($"<path d='{path}' fill='none' stroke='blue' stroke-width='2'/>");
        using var data = new MemoryStream();
        ProjectFile.Write(document, data);
        data.Position = 0;
        using var image = DocumentRenderer.Flatten(ProjectFile.Read(data));
        Assert.Equal(SKColors.Blue, image.GetPixel(9, 9));
        Assert.Equal(0, image.GetPixel(23, 9).Alpha);
        Assert.Equal(SKColors.Blue, image.GetPixel(22, 4));
    }

    [Theory]
    [InlineData("polyline points='4,4 28,4 28,28'", false)]
    [InlineData("path d='M4 4 L28 4 L28 28'", false)]
    [InlineData("path d='M4 4 L28 4 L28 28 Z'", true)]
    [InlineData("polygon points='4,4 28,4 28,28'", true)]
    public void OnlyExplicitCloseStrokesTheLastEdge(string geometry, bool closed)
    {
        var document = Import($"<{geometry} fill='red' stroke='#0000FFFF' stroke-width='6'/>");
        using var data = new MemoryStream();
        ProjectFile.Write(document, data);
        data.Position = 0;
        var loaded = ProjectFile.Read(data);
        Assert.Equal(closed, Assert.Single(loaded.Layers).Shape!.Path!.Closed);
        using var image = DocumentRenderer.Flatten(loaded);
        Assert.Equal(SKColors.Blue, image.GetPixel(16, 4));
        Assert.Equal(SKColors.Red, image.GetPixel(20, 13));
        Assert.Equal(closed ? 255 : 0, image.GetPixel(15, 17).Alpha);
    }
}
