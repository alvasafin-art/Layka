using System.IO.Compression;
using System.Text;
using Layka.Editing;
using Layka.IO;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Core.Tests;

public class VectorSourceTests
{
    private static Document Read(string body)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(
            $"<svg xmlns='http://www.w3.org/2000/svg' width='100' height='60'>{body}</svg>"));
        return Assert.IsType<Document>(SvgImporter.ReadVectors(stream));
    }

    private static Document Reopen(Document document)
    {
        using var data = new MemoryStream();
        ProjectFile.Write(document, data);
        data.Position = 0;
        using (var zip = new ZipArchive(data, ZipArchiveMode.Read, leaveOpen: true))
            Assert.DoesNotContain(zip.Entries, e => e.FullName.StartsWith("images/"));
        data.Position = 0;
        return ProjectFile.Read(data);
    }

    [Fact]
    public void Editable_blur_tracks_image_size_and_preserves_the_filter_color_space()
    {
        var doc = Read("""
            <defs><filter id="b"><feGaussianBlur stdDeviation="2"/></filter></defs>
            <g filter="url(#b)"><rect width="50" height="60" fill="red"/>
            <rect x="50" width="50" height="60" fill="blue"/></g>
            """);
        var session = new EditorSession(Reopen(doc));
        using var zoom = Pixels.NewColor(200, 120);
        session.RenderView(zoom, zoom.Info.Rect, new RenderView(2, SKPoint.Empty));
        session.ResizeImage(200, 120, null, ImageInterpolation.Nearest);
        using var resized = session.Flatten();
        Assert.True(zoom.GetPixelSpan().SequenceEqual(resized.GetPixelSpan()));
        Assert.InRange(resized.GetPixel(100, 60).Red, 150, 195);
        Assert.All(session.Document.AllLayers(), layer => Assert.Null(layer.CachedPixels));
    }

    [Fact]
    public void Kerning_and_baseline_offsets_survive_editable_text_export()
    {
        var doc = Read("""
            <text x="2" y="30" font-size="24" font-family="Arial" font-kerning="normal">AV</text>
            <text x="2" y="30" font-size="24" font-family="Arial" style="font-kerning:none;baseline-shift:5px">AV</text>
            """);
        Assert.True(doc.Layers[0].Text!.Kerning);
        Assert.False(doc.Layers[1].Text!.Kerning);
        Assert.Equal(5, doc.Layers[0].Transform.Y - doc.Layers[1].Transform.Y, 3);
        var saved = Reopen(doc);
        var svg = SvgExport.TryEncode(saved, 100, 60, new(ExportFormat.Svg, 100, 60, 90, ExportBackground.Transparent, true, true));
        Assert.NotNull(svg);
        using var input = new MemoryStream(svg);
        var again = Assert.IsType<Document>(SvgImporter.ReadVectors(input));
        Assert.True(again.Layers[0].Text!.Kerning);
        Assert.False(again.Layers[1].Text!.Kerning);
        using var original = DocumentRenderer.Flatten(doc);
        using var roundTrip = DocumentRenderer.Flatten(again);
        Assert.True(original.GetPixelSpan().SequenceEqual(roundTrip.GetPixelSpan()));
    }

    [Fact]
    public void Mixed_filter_spaces_convert_named_inputs_at_the_primitive_boundary()
    {
        var doc = Read("""
            <defs><filter id="fx" color-interpolation-filters="sRGB">
              <feFlood flood-color="#808080" result="grey"/>
              <feColorMatrix in="grey" color-interpolation-filters="linearRGB" type="matrix"
                values="0.5 0 0 0 0 0 0.5 0 0 0 0 0 0.5 0 0 0 0 0 1 0" result="dark"/>
              <feComposite in="dark" in2="SourceAlpha" operator="in"/>
            </filter></defs>
            <rect width="60" height="40" filter="url(#fx)"/>
            """);
        var saved = Reopen(doc);
        var bytes = SvgExport.TryEncode(saved, 100, 60, new(ExportFormat.Svg, 100, 60, 90, ExportBackground.Transparent, true, true));
        Assert.NotNull(bytes);
        using var input = new MemoryStream(bytes);
        foreach (var d in new[] { doc, saved, Assert.IsType<Document>(SvgImporter.ReadVectors(input)) })
        {
            using var image = DocumentRenderer.Flatten(d);
            Assert.InRange(image.GetPixel(20, 20).Red, 90, 94);
            Assert.Equal(0, d.RasterPixels());
        }
    }

    [Fact]
    public void Clip_and_soft_mask_are_applied_to_the_moved_result()
    {
        var doc = Read("""
            <defs>
              <filter id="f" filterUnits="userSpaceOnUse" x="0" y="0" width="100" height="60"><feOffset dx="40"/></filter>
              <clipPath id="c"><rect x="50" y="0" width="20" height="60"/></clipPath>
              <mask id="m" maskUnits="userSpaceOnUse" x="0" y="0" width="100" height="60">
                <rect width="100" height="60" fill="white" opacity=".5"/>
              </mask>
            </defs>
            <rect width="40" height="50" fill="red" filter="url(#f)" clip-path="url(#c)" mask="url(#m)"/>
            """);
        var reopened = Reopen(doc);
        var bytes = SvgExport.TryEncode(reopened, 100, 60, new(ExportFormat.Svg, 100, 60, 90, ExportBackground.Transparent, true, true));
        Assert.NotNull(bytes);
        Assert.Contains("clipPath", Encoding.UTF8.GetString(bytes));
        using var stream = new MemoryStream(bytes);
        foreach (var document in new[] { doc, doc.Clone(), reopened, Assert.IsType<Document>(SvgImporter.ReadVectors(stream)) })
        {
            using var image = DocumentRenderer.Flatten(document);
            Assert.Equal(0, image.GetPixel(44, 25).Alpha);
            Assert.InRange(image.GetPixel(58, 25).Alpha, 126, 129);
            Assert.Equal(0, image.GetPixel(76, 25).Alpha);
            Assert.Equal(0, document.RasterPixels());
        }
        var session = new EditorSession(doc);
        session.ResizeImage(200, 120);
        using var resized = DocumentRenderer.Flatten(Reopen(session.Document));
        Assert.InRange(resized.GetPixel(116, 50).Alpha, 126, 129);
        Assert.Equal(0, resized.GetPixel(88, 50).Alpha);
        Assert.Equal(0, resized.GetPixel(152, 50).Alpha);
    }

    [Fact]
    public void Fractional_scale_does_not_stretch_a_stroke_to_fill_the_preview_grid()
    {
        var document = Read("<path transform='scale(1.05494505)' d='M3 4L15 15' fill='none' stroke='red' stroke-width='1.8'/>");
        var layer = Assert.Single(document.Layers);
        Assert.Equal(1, layer.Matrix.ScaleX, 5);
        Assert.Equal(1, layer.Matrix.ScaleY, 5);
        Assert.Equal(1.8 * 1.05494505, layer.Shape!.StrokeWidth, 5);
        var thumb = layer.ThumbnailSource!;
        Assert.Equal(68, Math.Max(thumb.Width, thumb.Height));
        Assert.Null(layer.CachedPixels);
    }

    [Fact]
    public void Geometry_history_and_storage_survive_removing_the_preview()
    {
        var document = Read("<rect width='40' height='20' fill='red'/>");
        var layer = Assert.Single(document.Layers);
        var session = new EditorSession(document);
        var placement = layer.Matrix;
        var size = layer.SourceSize;
        Assert.Equal(LayerKind.Vector, layer.Kind);
        Assert.Null(layer.CachedPixels);
        session.SetShapeColor(layer, SKColors.Blue);
        Assert.Null(layer.CachedPixels);
        using var preview = layer.Pixels;
        Assert.NotNull(preview);
        layer.Pixels = null;
        Assert.Equal(placement, layer.Matrix);
        Assert.Equal(size, layer.SourceSize);
        using var after = DocumentRenderer.Flatten(Reopen(document));
        Assert.Equal(SKColors.Blue, after.GetPixel(10, 10));
        Assert.Null(layer.CachedPixels);
        session.RasterizeShape(layer);
        Assert.Equal(LayerKind.Raster, layer.Kind);
        Assert.Null(layer.Shape);
        session.Undo();
        Assert.True(session.Document.Find(layer.Id)!.IsVector);
    }

    [Fact]
    public void Native_shape_and_text_use_the_same_live_sources()
    {
        var session = new EditorSession(new Document(100, 60));
        var shape = session.AddShape(new ShapeStyle(ShapeKind.Ellipse, 0xff0044ff, 0), new SKRect(1, 1, 40, 40))!;
        var text = session.AddText(new SKPoint(30, 12), new TextStyle { Text = "A", Size = 18 });
        session.SetText(text, text.Text! with { Text = "Aa" });
        session.SetShapeColor(shape, SKColors.Red);
        using var before = session.Flatten();
        var reopened = Reopen(session.Document);
        using var after = DocumentRenderer.Flatten(reopened);
        Assert.True(before.GetPixelSpan().SequenceEqual(after.GetPixelSpan()));
        Assert.All(reopened.Layers, l => Assert.Equal(LayerKind.Vector, l.Kind));
        Assert.Equal(0, session.Document.RasterPixels());
        Assert.Equal(0, reopened.RasterPixels());
    }
}
