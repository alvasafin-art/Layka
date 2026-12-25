using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Layka.Editing;
using Layka.IO;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Core.Tests;

public class SvgImportCompatibilityTests
{
    private static Document Read(string body, string? rootAttributes = null, SvgImporter.SvgRasterizer? rasterizer = null)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(
            $"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 100 100'{rootAttributes}>{body}</svg>"));
        return Assert.IsType<Document>(SvgImporter.ReadVectors(input, rasterizer: rasterizer));
    }

    private static Document ReadRoot(string svg, SvgImporter.SvgRasterizer? rasterizer = null)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(svg));
        return Assert.IsType<Document>(SvgImporter.ReadVectors(input, rasterizer: rasterizer));
    }

    [Fact]
    public void Editor_metadata_vendor_css_and_unknown_at_rules_keep_the_document_vector()
    {
        var doc = Read("""
            <sodipodi:namedview id="namedview1" pagecolor="#ffffff" inkscape:zoom="1.5"/>
            <metadata>
              <rdf:RDF><cc:Work rdf:about=""><dc:format>image/svg+xml</dc:format></cc:Work></rdf:RDF>
            </metadata>
            <defs>
              <i:pgf id="Adobe_Illustrator_1">not artwork</i:pgf>
              <filter id="unused"><feGaussianBlur stdDeviation="2"/></filter>
            </defs>
            <style>
              /* Illustrator and Figma export noise, concatenated rules and comments */
              .st0 { enable-background:new 0 0 512 512; overflow:visible; isolation:isolate; pointer-events:none;
                     -webkit-transform:none; -ms-filter:none; paint-order:stroke fill; white-space:pre; line-height:1.2;
                     text-decoration:underline; font-variant:small-caps; mix-blend-mode:multiply; fill:#ff0000; }
              @media print { .st0 { fill:black } }
              @supports (fill:red) { .st0 { fill:black } }
              @keyframes pulse { from { opacity:0 } to { opacity:1 } }
              @unknown-feature whatever { .st0 { fill:black } }
              .parent { fill:#0000ff } .parent .highlight { fill:#00ff00 }
            </style>
            <rect id="tinted" class="st0" width="20" height="20"/>
            <g class="parent" id="blend-group" style="mix-blend-mode:screen"><rect id="nested" class="highlight" x="30" width="20" height="20"/></g>
            <path id="marked" d="M60 10h10v10h-10z" fill="#123456" marker-start="url(#m)" marker-end="url(#m)"/>
            <rect id="not-rendered" x="80" width="10" height="10" display="none"/>
            """,
            " xmlns:sodipodi='http://sodipodi.sourceforge.net/DTD/sodipodi-0.dtd' xmlns:inkscape='http://www.inkscape.org/namespaces/inkscape' xmlns:i='http://ns.adobe.com/AdobeIllustrator/10.0/' xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#' xmlns:cc='http://creativecommons.org/ns#' xmlns:dc='http://purl.org/dc/elements/1.1/'");
        var layers = doc.AllLayers().ToArray();
        var tinted = Assert.Single(layers, l => l.Name == "tinted");
        Assert.Equal((uint)SKColors.Red, tinted.Shape!.Fill);
        Assert.Equal(BlendMode.Multiply, tinted.Blend);
        var nested = Assert.Single(layers, l => l.Name == "nested");
        Assert.Equal((uint)SKColors.Lime, nested.Shape!.Fill);
        Assert.Equal(BlendMode.Screen, Assert.Single(doc.Layers, l => l.Name == "blend-group").Blend);
        Assert.Equal((uint)new SKColor(0x12, 0x34, 0x56), Assert.Single(layers, l => l.Name == "marked").Shape!.Fill);
        Assert.DoesNotContain(layers, l => l.Name == "not-rendered");
        Assert.DoesNotContain(layers, l => l.Name is "namedview1" or "Adobe_Illustrator_1");
    }

    [Fact]
    public void Nested_rules_and_at_rule_blocks_do_not_abort_concatenated_css()
    {
        var doc = Read("""
            <style>
              @media screen { .x { fill:black } }
              @supports (display:grid) { .x { fill:black } }
              @keyframes spin { from { opacity:0 } to { opacity:1 } }
              @page { margin:0 }
              .wrap { fill:red; &amp; .inner { fill:blue } }
              .a, .b { fill:magenta; fill-rule:evenodd }
            </style>
            <g class="wrap">
              <rect class="inner" width="10" height="10"/>
              <rect class="a" x="20" width="10" height="10"/>
              <rect class="b" x="40" width="10" height="10"/>
            </g>
            """);
        var group = Assert.Single(doc.Layers);
        Assert.Equal((uint)SKColors.Blue, group.Children[0].Shape!.Fill);
        Assert.Equal((uint)SKColors.Magenta, group.Children[1].Shape!.Fill);
        Assert.Equal((uint)SKColors.Magenta, group.Children[2].Shape!.Fill);
    }

    [Fact]
    public void Visibility_inherits_hidden_collapse_and_explicit_visible_override()
    {
        var doc = Read("""
            <g id="hidden" visibility="hidden">
              <rect id="inherits-hidden" width="10" height="10" fill="#ff0000"/>
              <rect id="shown" x="20" width="10" height="10" fill="#ff0000" visibility="visible"/>
            </g>
            <g id="all-hidden" visibility="collapse"><rect id="gone" x="40" width="10" height="10" fill="#ff0000"/></g>
            <rect id="collapse" x="60" width="10" height="10" fill="#ff0000" visibility="collapse"/>
            """);
        var layers = doc.AllLayers().ToArray();
        var hidden = Assert.Single(doc.Layers, l => l.Name == "hidden");
        Assert.True(hidden.Visible);
        Assert.False(Assert.Single(layers, l => l.Name == "inherits-hidden").Visible);
        Assert.True(Assert.Single(layers, l => l.Name == "shown").Visible);
        var allHidden = Assert.Single(doc.Layers, l => l.Name == "all-hidden");
        Assert.False(allHidden.Visible);
        Assert.False(Assert.Single(layers, l => l.Name == "gone").Visible);
        Assert.False(Assert.Single(layers, l => l.Name == "collapse").Visible);
        using var image = DocumentRenderer.Flatten(doc);
        Assert.Equal(SKColors.Red, image.GetPixel(25, 5));
        Assert.Equal(0, image.GetPixel(5, 5).Alpha);
        Assert.Equal(0, image.GetPixel(45, 5).Alpha);
        Assert.Equal(0, image.GetPixel(65, 5).Alpha);
    }

    [Fact]
    public void Nested_svg_frames_apply_local_viewbox_and_clip_to_the_viewport()
    {
        var doc = Read("""
            <rect id="backdrop" width="20" height="20" fill="#111111"/>
            <svg id="frame" x="40" y="30" width="100" height="80" viewBox="0 0 50 40">
              <rect id="inside" x="10" y="10" width="20" height="20" fill="#ff0000"/>
              <rect id="outside" x="-10" y="0" width="10" height="10" fill="#00ff00"/>
            </svg>
            """);
        Assert.Equal(2, doc.Layers.Count);
        var group = doc.Layers[1];
        Assert.True(group.IsGroup);
        Assert.Equal("frame", group.Name);
        Assert.Equal(2, group.Children.Count);
        var inside = Assert.Single(group.Children, l => l.Name == "inside");
        Assert.NotNull(inside.Shape);
        var outside = Assert.Single(group.Children, l => l.Name == "outside");
        Assert.NotNull(outside.Shape);
        Assert.NotNull(outside.VectorMask);
        using var image = DocumentRenderer.Flatten(doc);
        Assert.Equal(SKColors.Red, image.GetPixel(80, 70));
        Assert.Equal(0, image.GetPixel(35, 35).Alpha);
        Assert.Equal(new SKColor(0x11, 0x11, 0x11), image.GetPixel(5, 5));
    }

    [Fact]
    public void Nested_svg_overflow_visible_skips_viewport_mask_and_preserve_aspect_ratio_accepts_defer()
    {
        var doc = Read("""
            <svg id="frame" x="0" y="0" width="100" height="100" viewBox="0 0 50 25" preserveAspectRatio="  defer   xMidYMid   meet  " overflow="visible">
              <rect id="tile" width="10" height="10" fill="#ff0000"/>
            </svg>
            """);
        var group = Assert.Single(doc.Layers);
        Assert.Equal("frame", group.Name);
        var tile = Assert.Single(group.Children);
        // 100x100 viewport for a 50x25 viewBox: uniform factor 2, vertically centred at y=25.
        Assert.Null(tile.VectorMask);
        using var image = DocumentRenderer.Flatten(doc);
        Assert.Equal(0, image.GetPixel(50, 10).Alpha);
        Assert.Equal(SKColors.Red, image.GetPixel(10, 35));
    }

    [Fact]
    public void Root_preserve_aspect_ratio_with_defer_and_whitespace_is_honoured()
    {
        var doc = ReadRoot("""
            <svg xmlns="http://www.w3.org/2000/svg" width="100" height="100" viewBox="0 0 10 5" preserveAspectRatio=" defer  xMidYMid  meet ">
              <rect width="10" height="5" fill="#ff0000"/>
            </svg>
            """);
        var layer = Assert.Single(doc.Layers);
        using var image = DocumentRenderer.Flatten(doc);
        Assert.Equal(0, image.GetPixel(50, 10).Alpha);
        Assert.Equal(SKColors.Red, image.GetPixel(50, 50));
        Assert.NotNull(layer.Shape);
    }

    [Fact]
    public void Hsl_css4_colors_em_rem_ex_units_and_url_fallbacks_are_parsed()
    {
        var doc = Read("""
            <g font-size="10px">
              <rect id="hsl" x="1em" y="2rem" width="4em" height="2ex" fill="hsl(120 100% 50% / 50%)"/>
            </g>
            <rect id="hsla" x="50" width="20" height="20" fill="hsl(240, 100%, 50%)"/>
            <rect id="modern" x="70" width="20" height="20" fill="rgb(255 0 255 / 50%)"/>
            <rect id="grad-hue" x="100" width="20" height="20" fill="hsl(200grad 100% 50%)"/>
            <rect id="fallback-attr" x="10" y="60" width="10" height="10" fill="url(#missing) #00ff00"/>
            <rect id="fallback-style" x="30" y="60" width="10" height="10" style="fill:url('#missing') #ff0000"/>
            """);
        var hsl = Assert.Single(doc.AllLayers(), l => l.Name == "hsl");
        Assert.Equal((uint)new SKColor(0, 255, 0, 128), hsl.Shape!.Fill);
        // x=1em=10px, y=2rem=32px, width=4em=40px, height=2ex=10px plus the one-unit paint margin.
        Assert.Equal(9f, hsl.Transform.X, 2);
        Assert.Equal(31f, hsl.Transform.Y, 2);
        Assert.Equal(42f, hsl.Transform.Width, 2);
        Assert.Equal(12f, hsl.Transform.Height, 2);
        Assert.Equal((uint)SKColors.Blue, Assert.Single(doc.AllLayers(), l => l.Name == "hsla").Shape!.Fill);
        Assert.Equal((uint)new SKColor(255, 0, 255, 128), Assert.Single(doc.AllLayers(), l => l.Name == "modern").Shape!.Fill);
        // 200grad is 180deg, whose hue is cyan. Grad must be recognised before rad as a suffix.
        Assert.Equal((uint)new SKColor(0, 255, 255), Assert.Single(doc.AllLayers(), l => l.Name == "grad-hue").Shape!.Fill);
        Assert.Equal((uint)SKColors.Lime, Assert.Single(doc.AllLayers(), l => l.Name == "fallback-attr").Shape!.Fill);
        Assert.Equal((uint)SKColors.Red, Assert.Single(doc.AllLayers(), l => l.Name == "fallback-style").Shape!.Fill);
    }

    [Fact]
    public void Single_stop_gradients_become_solid_paint_of_that_stop()
    {
        var doc = Read("""
            <defs>
              <linearGradient id="solid"><stop offset="0" stop-color="#ff8000" stop-opacity=".5"/></linearGradient>
              <radialGradient id="empty"/>
            </defs>
            <rect id="one" width="30" height="30" fill="url(#solid)"/>
            <rect id="none" x="40" width="20" height="20" fill="url(#empty)"/>
            """);
        var one = Assert.Single(doc.AllLayers(), l => l.Name == "one");
        Assert.Null(one.Shape!.FillGradient);
        Assert.Equal((uint)new SKColor(255, 128, 0, 128), one.Shape.Fill);
        Assert.DoesNotContain(doc.AllLayers(), l => l.Name == "none");
        using var image = DocumentRenderer.Flatten(doc);
        Assert.Equal(new SKColor(255, 128, 0, 128), image.GetPixel(10, 10));
    }

    [Fact]
    public void Radial_gradients_support_illustrator_focal_point_and_figma_elliptical_transform()
    {
        var focalDoc = Read("""
            <defs>
              <radialGradient id="focal" cx="50%" cy="50%" r="50%" fx="20%" fy="30%" fr="0">
                <stop offset="0" stop-color="#ff0000"/><stop offset="1" stop-color="#0000ff"/>
              </radialGradient>
            </defs>
            <rect id="focal-rect" width="100" height="100" fill="url(#focal)"/>
            """);
        var ellipseDoc = Read("""
            <defs>
              <radialGradient id="ellipse" cx="50" cy="50" r="20" fx="50" fy="50" gradientUnits="userSpaceOnUse"
                gradientTransform="translate(50 50) scale(2 1) translate(-50 -50)">
                <stop offset="0" stop-color="#ff0000"/><stop offset="1" stop-color="#0000ff"/>
              </radialGradient>
            </defs>
            <rect id="ellipse-rect" x="0" y="0" width="100" height="100" fill="url(#ellipse)"/>
            """);
        var focal = Assert.Single(focalDoc.AllLayers(), l => l.Name == "focal-rect");
        Assert.True(focal.Shape!.FillGradient!.Radial);
        Assert.NotNull(focal.Shape.FillGradient.FocalX);
        Assert.NotNull(focal.Shape.FillGradient.FocalY);
        Assert.Null(focal.Shape.FillGradient.MinorX);
        using (var image = DocumentRenderer.Flatten(focalDoc))
        {
            // The focal point of the second rectangle is red, while a plain centred radial would be blue there.
            Assert.True(image.GetPixel(20, 30).Red > image.GetPixel(90, 30).Red);
            Assert.True(image.GetPixel(20, 30).Red > 180);
        }
        var ellipse = Assert.Single(ellipseDoc.AllLayers(), l => l.Name == "ellipse-rect");
        Assert.True(ellipse.Shape!.FillGradient!.Radial);
        Assert.NotNull(ellipse.Shape.FillGradient.MinorX);
        Assert.NotNull(ellipse.Shape.FillGradient.MinorY);
        using (var image = DocumentRenderer.Flatten(ellipseDoc))
        {
            // Elliptical: x radius 40, y radius 20. At (80,50) the normalised radius is .75; at (50,80) it is 1.5.
            var mid = image.GetPixel(80, 50);
            var beyond = image.GetPixel(50, 80);
            Assert.True(mid.Red > beyond.Red + 40);
            Assert.True(beyond.Blue > mid.Blue + 40);
        }
        var ringDoc = Read("""
            <defs>
              <radialGradient id="ring" cx="50%" cy="50%" r="50%" fx="50%" fy="50%" fr="25%">
                <stop offset="0" stop-color="#ff0000"/><stop offset="1" stop-color="#0000ff"/>
              </radialGradient>
            </defs>
            <rect id="ring-rect" width="100" height="100" fill="url(#ring)"/>
            """);
        var ring = Assert.Single(ringDoc.AllLayers());
        Assert.Equal(0.5, ring.Shape!.FillGradient!.FocalRadius, 3);
        using (var image = DocumentRenderer.Flatten(ringDoc))
        {
            Assert.True(image.GetPixel(50, 50).Red > 220);
            Assert.True(image.GetPixel(95, 50).Blue > image.GetPixel(50, 50).Blue + 100);
        }
        var nonSquare = ReadRoot("""
            <svg xmlns="http://www.w3.org/2000/svg" width="200" height="100" viewBox="0 0 200 100">
              <defs>
                <radialGradient id="obb" cx="50%" cy="50%" r="50%">
                  <stop offset="0" stop-color="#ff0000"/><stop offset="1" stop-color="#0000ff"/>
                </radialGradient>
              </defs>
              <rect id="obb-rect" width="200" height="100" fill="url(#obb)"/>
            </svg>
            """);
        var obb = Assert.Single(nonSquare.AllLayers());
        Assert.NotNull(obb.Shape!.FillGradient!.MinorX);
        using (var image = DocumentRenderer.Flatten(nonSquare))
        {
            var mid = image.GetPixel(150, 50);
            var beyond = image.GetPixel(100, 90);
            Assert.True(mid.Red > beyond.Red + 40);
            Assert.True(beyond.Blue > mid.Blue + 40);
        }
    }

    [Fact]
    public void Gradient_spread_methods_reflect_and_repeat_stay_editable()
    {
        var doc = Read("""
            <defs>
              <linearGradient id="rep" x1="0" x2="25" y1="0" y2="0" gradientUnits="userSpaceOnUse" spreadMethod="repeat">
                <stop offset="0" stop-color="#ff0000"/><stop offset="1" stop-color="#0000ff"/>
              </linearGradient>
              <linearGradient id="ref" x1="0" x2="25" y1="0" y2="0" gradientUnits="userSpaceOnUse" spreadMethod="reflect">
                <stop offset="0" stop-color="#ff0000"/><stop offset="1" stop-color="#0000ff"/>
              </linearGradient>
            </defs>
            <rect id="repeat" y="10" width="100" height="20" fill="url(#rep)"/>
            <rect id="reflect" y="50" width="100" height="20" fill="url(#ref)"/>
            """);
        var repeat = Assert.Single(doc.AllLayers(), l => l.Name == "repeat");
        var reflect = Assert.Single(doc.AllLayers(), l => l.Name == "reflect");
        Assert.Equal(GradientSpread.Repeat, repeat.Shape!.FillGradient!.Spread);
        Assert.Equal(GradientSpread.Reflect, reflect.Shape!.FillGradient!.Spread);
        using var image = DocumentRenderer.Flatten(doc);
        // Both rectangles are non-uniformly repeated/reflected beyond the 0..25 gradient range
        // (Pad would be solid blue past x=25). Sample equivalent phase positions with AA tolerance.
        var repeatA = image.GetPixel(10, 20);
        var repeatB = image.GetPixel(35, 20);
        Assert.InRange(Math.Abs(repeatA.Red - repeatB.Red), 0, 24);
        Assert.InRange(Math.Abs(repeatA.Blue - repeatB.Blue), 0, 24);
        Assert.True(repeatB.Red > repeatB.Blue);
        var repeatC = image.GetPixel(60, 20); // phase 2.4 -> .4, still outside the padded range
        Assert.True(repeatC.Red > repeatC.Blue);
        var reflectA = image.GetPixel(10, 60);
        var reflectB = image.GetPixel(40, 60);
        Assert.InRange(Math.Abs(reflectA.Red - reflectB.Red), 0, 24);
        Assert.InRange(Math.Abs(reflectA.Blue - reflectB.Blue), 0, 24);
        Assert.True(reflectB.Red > reflectB.Blue);
    }

    [Fact]
    public void Imported_focal_and_elliptical_radial_gradients_round_trip_through_editable_svg_export()
    {
        var doc = ReadRoot("""
            <svg xmlns="http://www.w3.org/2000/svg" width="200" height="100" viewBox="0 0 200 100">
              <defs>
                <radialGradient id="focal-export" cx="50" cy="50" r="40" fx="35" fy="40" gradientUnits="userSpaceOnUse">
                  <stop offset="0" stop-color="#ff0000"/><stop offset="1" stop-color="#0000ff"/>
                </radialGradient>
                <radialGradient id="ellipse-export" cx="0" cy="0" r="20" gradientUnits="userSpaceOnUse" gradientTransform="translate(150 50) scale(2 1)">
                  <stop offset="0" stop-color="#ff0000"/><stop offset="1" stop-color="#0000ff"/>
                </radialGradient>
              </defs>
              <rect id="focal-target" x="0" y="0" width="100" height="100" fill="url(#focal-export)"/>
              <rect id="ellipse-target" x="130" y="0" width="40" height="100" fill="url(#ellipse-export)"/>
            </svg>
            """);
        using var frame = DocumentRenderer.Flatten(doc);
        using var file = new MemoryStream(PageExport.Encode(frame, ExportFormat.Svg, 72, doc,
            new(ExportFormat.Svg, 200, 100, 90, ExportBackground.Transparent, true, true)));
        var back = Assert.IsType<Document>(SvgImporter.ReadVectors(file));
        var focal = Assert.Single(back.AllLayers(), l => l.Name == "focal-target");
        Assert.NotNull(focal.Shape?.FillGradient?.FocalX);
        var ellipse = Assert.Single(back.AllLayers(), l => l.Name == "ellipse-target");
        Assert.NotNull(ellipse.Shape?.FillGradient?.MinorX);
        using var image = DocumentRenderer.Flatten(back);
        Assert.True(image.GetPixel(35, 40).Red > image.GetPixel(90, 50).Red);
        Assert.True(image.GetPixel(35, 40).Red > 170);
        Assert.True(image.GetPixel(150, 50).Red > image.GetPixel(150, 85).Red + 40);
    }

    [Fact]
    public void Exported_rotated_elliptical_radial_gradient_maps_its_focal_point_through_gradient_transform()
    {
        var doc = ReadRoot("""
            <svg xmlns="http://www.w3.org/2000/svg" width="240" height="160" viewBox="0 0 240 160">
              <defs>
                <radialGradient id="rotated" gradientUnits="userSpaceOnUse" cx="120" cy="80" r="30" fx="136" fy="68" fr="4"
                    gradientTransform="rotate(35 120 80) translate(5 -3) scale(1.8 0.7)">
                  <stop offset="0" stop-color="#ff0000"/><stop offset="1" stop-color="#0000ff"/>
                </radialGradient>
              </defs>
              <rect id="rotated-radial" width="240" height="160" fill="url(#rotated)"/>
            </svg>
            """);
        var layer = Assert.Single(doc.AllLayers(), item => item.Name == "rotated-radial");
        var gradient = layer.Shape?.FillGradient;
        Assert.NotNull(gradient);
        Assert.NotNull(gradient.MinorX);
        Assert.NotNull(gradient.MinorY);
        Assert.NotNull(gradient.FocalX);
        Assert.NotNull(gradient.FocalY);
        Assert.True(gradient.FocalRadius > 0);

        using var frame = DocumentRenderer.Flatten(doc);
        using var file = new MemoryStream(PageExport.Encode(frame, ExportFormat.Svg, 72, doc,
            new(ExportFormat.Svg, 240, 160, 90, ExportBackground.Transparent, true, true)));
        var xml = XDocument.Load(file);
        var paint = Assert.Single(xml.Descendants(XName.Get("radialGradient", "http://www.w3.org/2000/svg")));
        var matrix = Regex.Matches(paint.Attribute("gradientTransform")!.Value,
            @"[-+]?(?:\d*\.\d+|\d+\.?)(?:[eE][-+]?\d+)?").Select(match => double.Parse(match.Value, CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(6, matrix.Length);
        var (a, b, c, d, tx, ty) = (matrix[0], matrix[1], matrix[2], matrix[3], matrix[4], matrix[5]);
        var fx = double.Parse(paint.Attribute("fx")!.Value, CultureInfo.InvariantCulture);
        var fy = double.Parse(paint.Attribute("fy")!.Value, CultureInfo.InvariantCulture);
        Assert.True(double.Parse(paint.Attribute("fr")!.Value, CultureInfo.InvariantCulture) > 0);

        // SVG gradientTransform="matrix(a b c d tx ty)" maps (x,y) to (a*x+c*y+tx, b*x+d*y+ty).
        var mappedX = a * fx + c * fy + tx;
        var mappedY = b * fx + d * fy + ty;
        // VectorGradient stores the focal centre as fractions of the layer bitmap.
        var expectedX = gradient.FocalX!.Value * layer.Pixels!.Width;
        var expectedY = gradient.FocalY!.Value * layer.Pixels.Height;
        Assert.InRange(Math.Abs(mappedX - expectedX), 0, 1e-3);
        Assert.InRange(Math.Abs(mappedY - expectedY), 0, 1e-3);
    }

    [Fact]
    public void Object_bounding_box_clip_paths_map_into_the_target_bounding_box()
    {
        var doc = Read("""
            <defs>
              <clipPath id="half" clipPathUnits="objectBoundingBox"><rect x="0" y="0" width="0.5" height="1"/></clipPath>
            </defs>
            <rect id="clipped" x="20" y="30" width="80" height="60" fill="#ff0000" clip-path="url(#half)"/>
            """);
        var layer = Assert.Single(doc.Layers);
        Assert.NotNull(layer.Shape);
        Assert.NotNull(layer.VectorMask);
        using var image = DocumentRenderer.Flatten(doc);
        Assert.Equal(SKColors.Red, image.GetPixel(30, 50));
        Assert.Equal(SKColors.Red, image.GetPixel(59, 80));
        Assert.Equal(0, image.GetPixel(61, 50).Alpha);
        Assert.Equal(0, image.GetPixel(80, 80).Alpha);
    }

    [Fact]
    public void Vector_effect_non_scaling_stroke_does_not_multiply_width_by_viewbox_scale()
    {
        var doc = ReadRoot("""
            <svg xmlns="http://www.w3.org/2000/svg" width="240" height="240" viewBox="0 0 24 24">
              <path id="fixed" d="M12 2 L12 22" fill="none" stroke="#ff0000" stroke-width="2" vector-effect="non-scaling-stroke"/>
              <path id="scaled" d="M4 2 L4 22" fill="none" stroke="#0000ff" stroke-width="2"/>
            </svg>
            """);
        var fixedLayer = Assert.Single(doc.Layers, l => l.Name == "fixed");
        var scaledLayer = Assert.Single(doc.Layers, l => l.Name == "scaled");
        Assert.Equal(2, fixedLayer.Shape!.StrokeWidth, 3);
        Assert.Equal(20, scaledLayer.Shape!.StrokeWidth, 3);
        using var image = DocumentRenderer.Flatten(doc);
        // Row y=120: the non-scaling red line stays about 2 pixels wide around x=120, while the normal
        // blue stroke at x=40 is scaled by 10 and spans about 20 pixels.
        Assert.InRange(Enumerable.Range(100, 40).Count(x => image.GetPixel(x, 120).Alpha > 32), 1, 4);
        Assert.InRange(Enumerable.Range(20, 40).Count(x => image.GetPixel(x, 120).Alpha > 32), 15, 24);
    }

    [Fact]
    public void Text_baseline_shift_and_uniform_inline_tspans_stay_editable()
    {
        var doc = Read("""
            <text id="plain" x="10" y="40" font-size="20" fill="#000000">Ag</text>
            <text id="middle" x="10" y="40" font-size="20" dominant-baseline="middle" fill="#000000">Ag</text>
            <text id="hanging" x="10" y="40" font-size="20" alignment-baseline="hanging" fill="#000000">Ag</text>
            <text id="inline" x="10" y="75" font-size="20" fill="#224488">Hello <tspan>mixed</tspan> world</text>
            <text id="flow" x="10" y="95" font-size="12" fill="#224488"><tspan>One</tspan> <tspan>two</tspan></text>
            """);
        var plain = Assert.Single(doc.AllLayers(), l => l.Name == "plain");
        var middle = Assert.Single(doc.AllLayers(), l => l.Name == "middle");
        var hanging = Assert.Single(doc.AllLayers(), l => l.Name == "hanging");
        Assert.NotNull(plain.Text);
        Assert.NotNull(middle.Text);
        Assert.NotNull(hanging.Text);
        using var font = new SKFont(Layka.Text.TextLayout.TypefaceFor(plain.Text), 20) { Hinting = SKFontHinting.None };
        var metrics = font.Metrics;
        Assert.Equal((metrics.XHeight > 0 ? metrics.XHeight : 10) / 2, middle.Transform.Y - plain.Transform.Y, 3);
        Assert.Equal(-metrics.Ascent * .8, hanging.Transform.Y - plain.Transform.Y, 3);
        var inline = Assert.Single(doc.AllLayers(), l => l.Name == "inline");
        Assert.Equal("Hello mixed world", inline.Text!.Text);
        var flow = Assert.Single(doc.AllLayers(), l => l.Name == "flow");
        Assert.Equal("One two", flow.Text!.Text);
        Assert.All(new[] { plain, middle, hanging, inline, flow }, layer => Assert.Null(layer.Shape));
    }

    [Fact]
    public void Positioned_tspan_lines_stay_editable_text_layers_in_a_named_group()
    {
        var doc = Read("""
            <text id="lines" x="10" y="20" font-size="14" fill="#112233">
              <tspan x="10" y="20">First</tspan>
              <tspan x="10" y="38">Second</tspan>
            </text>
            """);
        var group = Assert.Single(doc.Layers);
        Assert.True(group.IsGroup);
        Assert.Equal("lines", group.Name);
        Assert.Equal(2, group.Children.Count);
        Assert.Equal("First", group.Children[0].Text!.Text);
        Assert.Equal("Second", group.Children[1].Text!.Text);
        Assert.All(group.Children, layer => Assert.Null(layer.Shape));
    }

    [Fact]
    public void Relative_external_use_is_resolved_inside_the_document_directory()
    {
        var folder = Directory.CreateTempSubdirectory("layka-svg-use-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "shape.svg"), """
                <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 10"><rect width="10" height="10" fill="#ff0000"/></svg>
                """);
            var main = Path.Combine(folder, "main.svg");
            File.WriteAllText(main, """
                <svg xmlns="http://www.w3.org/2000/svg" width="20" height="20" viewBox="0 0 20 20">
                  <use href="shape.svg" x="5" y="5" width="10" height="10"/>
                </svg>
                """);
            var doc = SvgImporter.LoadSmartObject(main, out var fallback, long.MaxValue);
            Assert.False(fallback);
            Assert.Contains(doc.AllLayers(), l => l.Shape != null);
            using var image = DocumentRenderer.Flatten(doc);
            Assert.Equal(SKColors.Red, image.GetPixel(10, 10));
            Assert.Equal(0, image.GetPixel(2, 2).Alpha);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void Broken_xml_is_the_only_reason_for_a_null_vector_read_besides_budgets()
    {
        using var broken = new MemoryStream(Encoding.UTF8.GetBytes("<svg><rect></svg>"));
        Assert.Null(SvgImporter.ReadVectors(broken, rasterizer: SolidRasterizer(SKColors.Magenta, [])));
        using var minimal = new MemoryStream(Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' width='10' height='10'><rect width='10' height='10'/></svg>"));
        Assert.NotNull(SvgImporter.ReadVectors(minimal));
    }

    [Fact]
    public void Complex_text_with_mixed_tspans_stroke_and_gradient_is_outlined_as_vector_shapes()
    {
        var doc = Read("""
            <defs>
              <linearGradient id="text-shade" x1="0" y1="0" x2="1" y2="0">
                <stop offset="0" stop-color="#ff0000"/><stop offset="1" stop-color="#0000ff"/>
              </linearGradient>
            </defs>
            <text id="mixed" x="8" y="30" font-size="20" fill="#000000">Red<tspan fill="#ff0000"> bold</tspan><tspan font-size="12" fill="#0000ff"> small</tspan></text>
            <text id="outlined" x="8" y="60" font-size="24" fill="#ffcc00" stroke="#000000" stroke-width="2">Outlined</text>
            <text id="gradient" x="8" y="90" font-size="24" fill="url(#text-shade)">Gradient</text>
            """);
        var all = doc.AllLayers().ToArray();
        Assert.DoesNotContain(all, l => l.Text != null);
        Assert.Contains(all, l => l.Name.Contains("Red", StringComparison.Ordinal) || l.Name == "mixed");
        var outlined = all.Where(l => l.Name.Equals("outlined", StringComparison.OrdinalIgnoreCase) && l.Shape != null).ToArray();
        Assert.NotEmpty(outlined);
        Assert.Contains(outlined, l => l.Shape!.Fill == (uint)new SKColor(0xff, 0xcc, 0x00) && l.Shape.Stroke == (uint)SKColors.Black);
        var gradient = all.Where(l => l.Name.Equals("gradient", StringComparison.OrdinalIgnoreCase) && l.Shape != null).ToArray();
        Assert.NotEmpty(gradient);
        Assert.All(gradient, l => Assert.NotNull(l.Shape!.FillGradient));
        using var image = DocumentRenderer.Flatten(doc);
        Assert.True(image.GetPixel(12, 20).Alpha > 0 || image.GetPixel(14, 22).Alpha > 0);
        Assert.Contains(Enumerable.Range(8, 100), x => image.GetPixel(x, 88).Alpha > 0);
        var colors = Enumerable.Range(8, 110).Select(x => image.GetPixel(x, 88)).Where(c => c.Alpha > 0).ToArray();
        Assert.Contains(colors, c => c.Red > c.Blue + 40);
        Assert.Contains(colors, c => c.Blue > c.Red + 40);
    }

    [Fact]
    public void Large_complex_contours_above_the_old_4096_node_cap_stay_vector()
    {
        var points = string.Join(" ", Enumerable.Range(0, 5000).Select(i =>
        {
            var angle = i * Math.PI * 2 / 5000;
            return FormattableString.Invariant($"{50 + 45 * Math.Cos(angle):0.###},{50 + 45 * Math.Sin(angle):0.###}");
        }));
        var doc = Read($"<polygon id='detailed' points='{points}' fill='#ff0000'/>");
        var layer = Assert.Single(doc.Layers);
        Assert.NotNull(layer.Shape?.Path);
        Assert.True(layer.Shape.Path.Nodes.Length > 4096);
        Assert.True(layer.Shape.Path.Nodes.Length <= DocumentLimits.MaxVectorNodesPerPath);
        // Editing operations use the same raised ceiling as import; a detailed contour can still be cut.
        var original = layer.Shape.Path;
        var cut = original.CutSegment(1, .5);
        Assert.NotSame(original, cut);
        Assert.Equal(original.Nodes.Length + 2, cut.Nodes.Length);
        // Saving and reopening normalises the path; the raised limit must not truncate it back to 4096.
        using var stream = new MemoryStream();
        ProjectFile.Write(doc, stream);
        stream.Position = 0;
        var reopened = ProjectFile.Read(stream);
        var saved = Assert.Single(reopened.Layers);
        Assert.Equal(layer.Shape.Path.Nodes.Length, saved.Shape!.Path!.Nodes.Length);
        using var image = DocumentRenderer.Flatten(reopened);
        Assert.Equal(SKColors.Red, image.GetPixel(50, 50));
    }

    [Fact]
    public void Simple_fe_drop_shadow_maps_to_native_layer_effect_without_raster_branch()
    {
        var seen = new List<string>();
        var doc = Read("""
            <defs>
              <filter id="shadow" x="-20%" y="-20%" width="140%" height="140%">
                <feDropShadow dx="2" dy="3" stdDeviation="1" flood-color="#000000" flood-opacity=".5"/>
              </filter>
            </defs>
            <rect id="shadowed" width="30" height="20" fill="#ff0000" filter="url(#shadow)"/>
            <rect id="other" x="50" width="20" height="20" fill="#0000ff"/>
            """, rasterizer: SolidRasterizer(SKColors.Magenta, seen));
        Assert.Empty(seen);
        Assert.DoesNotContain(doc.AllLayers(), l => l.Shape == null && l.Pixels != null);
        var shadowed = Assert.Single(doc.AllLayers(), l => l.Name == "shadowed");
        Assert.NotNull(shadowed.Shape);
        var shadow = shadowed.Effects?.Shadow;
        Assert.NotNull(shadow);
        Assert.Equal(Math.Sqrt(13), shadow!.Distance, 2);
        Assert.Equal(2, shadow.Blur, 2);
        Assert.Equal(0.5, shadow.Opacity, 3);
        Assert.Equal((uint)SKColors.Red, shadowed.Shape.Fill);
        Assert.NotNull(Assert.Single(doc.AllLayers(), l => l.Name == "other").Shape);
    }

    [Fact]
    public void Complex_filter_and_mask_branches_are_isolated_as_raster_layers_while_other_shapes_stay_editable()
    {
        foreach (var (attribute, definition) in new[]
        {
            ("filter", "<filter id='complex'><feComponentTransfer/><feGaussianBlur stdDeviation='2 3'/></filter>"),
            ("mask", "<mask id='complex' transform='rotateX(45deg)'><rect width='15' height='20' fill='#ffffff' opacity='.4'/></mask>")
        })
        {
            var seen = new List<string>();
            var svg = $$"""
                <svg xmlns="http://www.w3.org/2000/svg" width="100" height="100" viewBox="0 0 100 100">
                  <defs>{{definition}}</defs>
                  <path id="plain" d="M10 10h20v20h-20z" fill="#00c000"/>
                  <rect id="special" x="60" y="20" width="30" height="20" fill="#ff0000" {{attribute}}="url(#complex)" opacity=".5" mix-blend-mode="multiply"/>
                  <circle id="plain-two" cx="30" cy="75" r="10" fill="#0000ff"/>
                </svg>
                """;
            var doc = ReadRoot(svg, SolidRasterizer(SKColors.Magenta, seen));
            var layers = doc.AllLayers().ToArray();
            Assert.Single(seen);
            Assert.Contains("id=\"special\"", seen[0]);
            Assert.DoesNotContain("id=\"plain\"", seen[0]);
            if (attribute == "filter") Assert.Contains("feGaussianBlur", seen[0]);
            else Assert.Contains("id=\"complex\"", seen[0]);
            var raster = Assert.Single(layers, l => l.Pixels != null && l.Shape == null && l.Text == null);
            Assert.Equal("special", raster.Name);
            Assert.Equal(0.5, raster.Opacity, 3);
            Assert.Equal(BlendMode.Multiply, raster.Blend);
            Assert.True(raster.Bounds.Contains(75, 30));
            Assert.True(raster.Pixels!.Width >= 30 && raster.Pixels.Height >= 20);
            var editable = layers.Where(l => l.Shape != null).ToArray();
            Assert.Equal(2, editable.Length);
            Assert.Contains(editable, l => l.Name == "plain");
            Assert.Contains(editable, l => l.Name == "plain-two");
            using var image = DocumentRenderer.Flatten(doc);
            Assert.Equal(new SKColor(0, 0xc0, 0), image.GetPixel(20, 20));
            Assert.Equal(SKColors.Blue, image.GetPixel(30, 75));
            var mixed = image.GetPixel(75, 30);
            Assert.InRange(mixed.Alpha, 120, 136);
            Assert.True(mixed.Red >= mixed.Green && mixed.Blue >= mixed.Green);
        }
    }

    [Fact]
    public void Missing_rasterizer_skips_only_the_unsupported_branch_and_keeps_other_vectors()
    {
        foreach (var attribute in new[] { "filter", "mask" })
        {
            var definition = attribute == "filter"
                ? "<filter id='complex'><feComponentTransfer/><feGaussianBlur stdDeviation='2 3'/></filter>"
                : "<mask id='complex' transform='rotateX(45deg)'><rect width='15' height='20' fill='#ffffff' opacity='.4'/></mask>";
            var doc = Read($"""
                <defs>{definition}</defs>
                <path id="plain" d="M10 10h20v20h-20z" fill="#00c000"/>
                <rect id="special" x="60" y="20" width="30" height="20" fill="#ff0000" {attribute}="url(#complex)"/>
                """);
            var layers = doc.AllLayers().ToArray();
            Assert.DoesNotContain(layers, l => l.Shape == null && l.Pixels != null);
            Assert.Single(layers, l => l.Name == "plain" && l.Shape != null);
            using var image = DocumentRenderer.Flatten(doc);
            Assert.Equal(new SKColor(0, 0xc0, 0), image.GetPixel(20, 20));
            Assert.Equal(0, image.GetPixel(75, 30).Alpha);
        }
    }

    [Fact]
    public void Filtered_group_branch_rasterizes_its_children_without_touching_siblings()
    {
        var seen = new List<string>();
        var doc = Read("""
            <defs><filter id="soft"><feComponentTransfer/><feGaussianBlur stdDeviation="2 3"/></filter></defs>
            <path id="plain" d="M10 85h20v15h-20z" fill="#00c000"/>
            <g id="soft-group" filter="url(#soft)" opacity=".6">
              <rect id="inside-a" x="40" y="20" width="20" height="20" fill="#ff0000"/>
              <circle id="inside-b" cx="75" cy="30" r="10" fill="#0000ff"/>
            </g>
            """, rasterizer: SolidRasterizer(SKColors.Magenta, seen));
        Assert.Single(seen);
        Assert.Contains("id=\"inside-a\"", seen[0]);
        Assert.Contains("id=\"inside-b\"", seen[0]);
        Assert.DoesNotContain("id=\"plain\"", seen[0]);
        var graph = doc.Layers;
        Assert.Equal(2, graph.Count);
        Assert.Equal("plain", graph[0].Name);
        Assert.NotNull(graph[0].Shape);
        var branch = Assert.Single(graph, l => l.Name == "soft-group");
        Assert.NotNull(branch.Pixels);
        Assert.Null(branch.Shape);
        Assert.Equal(0.6, branch.Opacity, 3);
        Assert.True(branch.Bounds.Contains(75, 30));
        using var image = DocumentRenderer.Flatten(doc);
        Assert.Equal(new SKColor(0, 0xc0, 0), image.GetPixel(20, 92));
        Assert.True(image.GetPixel(75, 30).Alpha > 0);
    }

    [Fact]
    public void Foreign_object_and_pattern_branches_do_not_collapse_neighbouring_paths()
    {
        var seen = new List<string>();
        var doc = Read("""
            <defs>
              <pattern id="dots" width="4" height="4" patternUnits="userSpaceOnUse"><circle cx="2" cy="2" r="1.5" fill="#000000"/></pattern>
            </defs>
            <path id="plain" d="M10 10h20v20h-20z" fill="#00c000"/>
            <rect id="patterned" x="40" y="10" width="20" height="20" fill="url(#dots)"/>
            <foreignObject id="foreign" x="65" y="10" width="25" height="25"><div xmlns="http://www.w3.org/1999/xhtml">HTML</div></foreignObject>
            """, rasterizer: SolidRasterizer(SKColors.Magenta, seen));
        Assert.Single(seen);
        var layers = doc.AllLayers().ToArray();
        Assert.Equal("foreign", Assert.Single(layers, l => l.Shape == null && l.Pixels != null).Name);
        Assert.Contains(layers, l => l.Shape != null && l.VectorMask != null);
        var plain = Assert.Single(layers, l => l.Name == "plain");
        Assert.NotNull(plain.Shape);
        using var image = DocumentRenderer.Flatten(doc);
        Assert.Equal(new SKColor(0, 0xc0, 0), image.GetPixel(20, 20));
        Assert.True(image.GetPixel(50, 20).Alpha > 0);
        Assert.True(image.GetPixel(75, 20).Alpha > 0);
    }

    [Fact]
    public void External_use_and_missing_paint_references_are_skipped_while_local_artwork_remains()
    {
        var seen = new List<string>();
        var doc = Read("""
            <rect id="base" width="5" height="5" fill="#ff0000"/>
            <use href="file:///not-a-file.svg"/>
            <use href="https://example.invalid/icon.svg#shape"/>
            <rect id="missing-paint" x="10" width="5" height="5" fill="url(#absent)"/>
            <rect id="missing-filter" x="20" width="5" height="5" fill="#00ff00" filter="url(#absent)"/>
            """);
        var names = doc.AllLayers().Select(l => l.Name).ToArray();
        Assert.Contains("base", names);
        Assert.Contains("missing-filter", names);
        Assert.DoesNotContain("missing-paint", names);
        Assert.DoesNotContain(doc.AllLayers(), l => l.Shape == null && l.Pixels != null);
    }

    private static SvgImporter.SvgRasterizer SolidRasterizer(SKColor color, List<string> seen) => (svg, scale) =>
    {
        seen.Add(svg);
        var width = (int)Math.Ceiling(double.Parse(Regex.Match(svg, "width=\"([0-9.]+)\"").Groups[1].Value, CultureInfo.InvariantCulture));
        var height = (int)Math.Ceiling(double.Parse(Regex.Match(svg, "height=\"([0-9.]+)\"").Groups[1].Value, CultureInfo.InvariantCulture));
        using var bitmap = new SKBitmap(Math.Max(1, width), Math.Max(1, height));
        using (var canvas = new SKCanvas(bitmap)) canvas.Clear(color);
        return ImageFiles.Encode(bitmap, ExportFormat.Png);
    };
}
