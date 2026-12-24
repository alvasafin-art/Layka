using System.Text;
using Layka.Editing;
using Layka.IO;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Core.Tests;

public class EditableSvgTests
{
    private static Document? Read(string body)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(
            $"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 100 100'>{body}</svg>"));
        return SvgImporter.ReadVectors(input);
    }

    [Fact]
    public void Stylesheet_cascade_respects_specificity_inheritance_and_inline_priority()
    {
        var doc = Assert.IsType<Document>(Read("""
            <style>
                #first,.paint {fill:red}
                g > rect.paint {fill:blue}
                g .paint {stroke:currentColor;stroke-width:2px}
                [data-active] {fill:gold !important}
            </style>
            <g color="#147ace">
                <rect class="paint" id="first" width="20" height="20"/>
                <rect class="paint" width="20" height="20" x="30"/>
                <rect data-active="yes" class="paint" style="fill:red" width="20" height="20" x="60"/>
            </g>
            """));
        var children = Assert.Single(doc.Layers).Children;
        Assert.Equal((uint)SKColors.Red, children[0].Shape!.Fill);
        Assert.Equal((uint)SKColors.Blue, children[1].Shape!.Fill);
        Assert.Equal((uint)SKColors.Gold, children[2].Shape!.Fill);
        Assert.All(children, item => Assert.Equal(0xff147aceu, item.Shape!.Stroke));
    }

    [Fact]
    public void Scoped_variables_and_design_tool_fallbacks_resolve_to_editable_paints()
    {
        var doc = Assert.IsType<Document>(Read("""
            <style>:root { --ink:#ff0000; --accent:var(--ink) } .icon { fill:var(--ink) }</style>
            <g style="--ink:#0000ff">
              <rect class="icon" width="20" height="20"/>
              <rect x="20" fill="var(--accent)" width="20" height="20"/>
              <rect x="40" fill="var(--fill-0, var(--missing, #008000))" width="20" height="20"/>
              <text x="20" y="65" xml:space="preserve">A   B</text>
            </g>
            """));
        var children = Assert.Single(doc.Layers).Children;
        Assert.Equal((uint)SKColors.Blue, children[0].Shape!.Fill);
        Assert.Equal((uint)SKColors.Red, children[1].Shape!.Fill);
        Assert.Equal((uint)SKColors.Green, children[2].Shape!.Fill);
        Assert.Equal("A   B", children[3].Text!.Text);
    }

    [Fact]
    public void Mixed_artwork_survives_project_and_edited_svg_export()
    {
        using var pixel = Pixels.NewColor(2, 2);
        pixel.Erase(SKColors.Navy);
        var image = Convert.ToBase64String(ImageFiles.Encode(pixel, ExportFormat.Png));
        var doc = Assert.IsType<Document>(Read($$"""
            <defs>
              <style>
                @font-face {font-family: Demo;src:url(data:font/woff2;base64,AAAA) format('woff2')}
                @font-face {font-family: Demo;src:url('https://example.invalid/font.woff2')}
                .label {font-family:Demo,sans-serif;font-weight:600;font-size:14px;fill:white;text-rendering:geometricPrecision}
              </style>
              <path id="mark" d="M5 5H30V35H5Z" fill="red"/>
            </defs>
            <image width="100" height="100" href="data:image/png;base64,{{image}}"/>
            <g id="badge" transform="translate(6,8)">
              <use href="#mark" x="3"/>
              <text class="label" x="6" y="65">2,5 м</text>
            </g>
            """));
        var group = doc.Layers[1];
        Assert.Equal("badge", group.Name);
        var label = group.Children.Last();
        Assert.Equal(600, label.Text!.FontStyle!.Weight);
        Assert.Equal("2,5 м", label.Text.Text);
        var original = label.Text.FontSource!;
        Assert.NotNull(original);
        var session = EditorSession.NewCanvas(100, 100);
        session.PlaceSvg(doc, "SVG", generated: original);
        Assert.True(session.ActiveLayer!.IsGroup);
        session.Begin("Edit fill");
        var shape = session.Document.AllLayers().Single(l => l.Shape != null);
        shape.Shape = shape.Shape! with { Fill = (uint)SKColors.Lime };
        shape.Pixels = EditorSession.RenderShape(shape.Shape, shape.Pixels!.Width, shape.Pixels.Height);
        session.Commit();
        using var data = new MemoryStream();
        ProjectFile.Write(session.Document, data);
        data.Position = 0;
        var opened = ProjectFile.Read(data);
        Assert.Equal(original.Bytes.ToArray(), opened.ActiveLayer!.OriginalSvg.ToArray());
        Assert.Same(opened.ActiveLayer.ArtworkSource, opened.AllLayers().Single(l => l.Text != null).Text!.FontSource);
        using var frame = DocumentRenderer.Flatten(opened);
        var bytes = PageExport.Encode(frame, ExportFormat.Svg, 72, opened,
            new(ExportFormat.Svg, 100, 100, 90, ExportBackground.Transparent, true, true));
        Assert.DoesNotContain("example.invalid", Encoding.UTF8.GetString(bytes));
        using var svg = new MemoryStream(bytes);
        var back = Assert.IsType<Document>(SvgImporter.ReadVectors(svg));
        Assert.Equal("2,5 м", back.AllLayers().Single(l => l.Text != null).Text!.Text);
        Assert.Equal((uint)SKColors.Lime, back.AllLayers().Single(l => l.Shape != null).Shape!.Fill);
        using var result = DocumentRenderer.Flatten(back);
        Assert.Equal(SKColors.Lime, result.GetPixel(24, 26));
        Assert.Equal(SKColors.Navy, result.GetPixel(75, 75));
        session.Undo();
        session.Undo();
        Assert.Single(session.Document.Layers);
    }

    [Fact]
    public void Export_never_silently_flattens_live_artwork_with_unsupported_effects()
    {
        var doc = Assert.IsType<Document>(Read("<rect width='40' height='30'/>"));
        using var frame = DocumentRenderer.Flatten(doc);
        doc.Layers[0].FillOpacity = 0.5f;
        Assert.Throws<InvalidDataException>(() => PageExport.Encode(frame, ExportFormat.Svg, 72, doc));
    }

    [Fact]
    public void Clipping_gradient_and_dashed_stroke_round_trip_as_live_properties()
    {
        var doc = Assert.IsType<Document>(Read("""
            <defs>
              <clipPath id="crop"><rect x="25" width="50" height="100"/></clipPath>
              <radialGradient id="r"><stop stop-color="red"/><stop offset="1" stop-color="blue"/></radialGradient>
            </defs>
            <g clip-path="url(#crop)">
              <rect width="100" height="100" style="fill:url(#r);stroke:black;stroke-dasharray:3,2"/>
            </g>
            """));
        using var frame = DocumentRenderer.Flatten(doc);
        using var file = new MemoryStream(PageExport.Encode(frame, ExportFormat.Svg, 72, doc,
            new(ExportFormat.Svg, 100, 100, 90, ExportBackground.Transparent, true, true)));
        var back = Assert.IsType<Document>(SvgImporter.ReadVectors(file));
        var layer = back.AllLayers().Single(l => l.Shape != null);
        Assert.NotNull(layer.VectorMask);
        Assert.True(layer.Shape!.FillGradient!.Radial);
        Assert.NotNull(layer.Shape.Dash);
        using var image = DocumentRenderer.Flatten(back);
        Assert.Equal(0, image.GetPixel(10, 50).Alpha);
        Assert.True(image.GetPixel(50, 50).Red > 235);
    }

    [Theory]
    [InlineData("<g style='--a:var(--b);--b:var(--a)'><rect width='3' height='3' fill='var(--a)'/></g>")]
    [InlineData("<use href='file:///not-a-file.svg'/>")]
    [InlineData("<defs><g id='a'><use href='#a'/></g></defs><use href='#a'/>")]
    [InlineData("<rect width='10' height='10' style='filter:url(#unsupported)'/>")]
    public void Unsupported_or_cyclic_sources_do_not_produce_partial_artwork(string extra) =>
        Assert.Null(Read("<rect width='5' height='5'/>" + extra));
}
