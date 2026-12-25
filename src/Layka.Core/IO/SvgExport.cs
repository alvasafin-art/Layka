using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Layka.Editing;
using Layka.Filters;
using Layka.Model;
using Layka.Rendering;
using Layka.Text;
using SkiaSharp;

namespace Layka.IO;

/// <summary>Write live artwork in its current state. Original provider bytes are a separate action.</summary>
internal sealed partial class SvgExport
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";
    private readonly XElement definitions = new(Svg + "defs");
    private readonly HashSet<string> fonts = [];
    private int sequence;

    internal static byte[]? TryEncode(Document document, int width, int height, RasterExportOptions options)
    {
        if (document.SceneCamera != null || document.Layers.Count == 0) return null;
        var writer = new SvgExport();
        var pad = options.IncludeBleed ? RasterExportOptions.Bleed(document) : 0;
        var frame = FormattableString.Invariant($"{-pad} {-pad} {document.Width + 2 * pad} {document.Height + 2 * pad}");
        var root = new XElement(Svg + "svg", new XAttribute("width", width), new XAttribute("height", height),
            new XAttribute("viewBox", frame), new XAttribute("preserveAspectRatio", "none"), writer.definitions);
        if (options.Background != ExportBackground.Transparent)
            root.Add(new XElement(Svg + "rect", new XAttribute("x", -pad), new XAttribute("y", -pad),
                new XAttribute("width", document.Width + 2 * pad), new XAttribute("height", document.Height + 2 * pad),
                new XAttribute("fill", options.Background == ExportBackground.White ? "white" : "black")));
        foreach (var layer in document.Layers)
            if (!writer.Write(layer, root)) return null;
        if (writer.fonts.Count > 0)
            writer.definitions.Add(new XElement(Svg + "style", string.Join("\n", writer.fonts)));
        if (!writer.definitions.HasElements) writer.definitions.Remove();
        return Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting));
    }

    private bool Write(Layer layer, XElement parent)
    {
        if (!layer.Visible) return true;
        if (layer.IsAdjustment || layer.Mask != null || layer.HasWarp || layer.Clipped || layer.IsSmartObject ||
            layer.FilterSource != null || layer.FillOpacity != 1 ||
            layer.Blend.IsCustom() || !layer.BlendIf.IsIdentity ||
            layer.LayoutFrame != null || layer.SceneModel != null || layer.SceneDepth != null) return false;
        var node = new XElement(Svg + "g", new XAttribute("data-name", layer.Name));
        if (layer.Opacity < 1) node.SetAttributeValue("opacity", layer.Opacity);
        if (layer.IsGroup && layer.Blend == BlendMode.Normal) node.SetAttributeValue("style", "isolation:isolate");
        if (layer.Blend is not (BlendMode.Normal or BlendMode.PassThrough))
            node.SetAttributeValue("style", "mix-blend-mode:" + layer.Blend.DisplayName().ToLowerInvariant().Replace(' ', '-'));
        if (layer.Effects?.Visible() is { IsEmpty: false } effects)
        {
            if (layer.IsGroup || effects.Count != 1 || effects.Shadow is not { } shadow) return false;
            var (x, y) = shadow.Offset;
            var color = new SKColor(shadow.Color);
            var id = $"shadow{++sequence}";
            definitions.Add(new XElement(Svg + "filter", new XAttribute("id", id),
                new XAttribute("x", "-100%"), new XAttribute("y", "-100%"),
                new XAttribute("width", "300%"), new XAttribute("height", "300%"),
                new XElement(Svg + "feDropShadow", new XAttribute("dx", x), new XAttribute("dy", y),
                    new XAttribute("stdDeviation", shadow.Blur / 2), new XAttribute("flood-opacity", shadow.Opacity),
                    new XAttribute("flood-color", $"#{color.Red:x2}{color.Green:x2}{color.Blue:x2}"))));
            node.SetAttributeValue("filter", $"url(#{id})");
        }
        parent.Add(node);
        if (layer.IsGroup)
        {
            if (layer.VectorMask != null) return false;
            if (layer.SvgClip is { } compositeClip)
            {
                using var groupPath = SvgFilter.ClipOutline(layer, compositeClip);
                WriteClip(node, groupPath, compositeClip.EvenOdd);
            }
            var count = layer.Children.Count;
            if (layer.SvgFilter is { } filter) WriteFilter(layer, node, filter);
            else if (layer.Blend == BlendMode.Normal && count > 0 && layer.Children[^1] is
                { Visible: true, Adjustment: GaussianBlurAdjustment blur, Opacity: 1, FillOpacity: 1,
                  Blend: BlendMode.Normal, Mask: null, VectorMask: null, Clipped: false } adjustment &&
                adjustment.BlendIf.IsIdentity && adjustment.Effects?.Visible() is not { IsEmpty: false })
            {
                var id = $"blur{++sequence}";
                definitions.Add(new XElement(Svg + "filter", new XAttribute("id", id),
                    new XAttribute("x", "-100%"), new XAttribute("y", "-100%"),
                    new XAttribute("width", "300%"), new XAttribute("height", "300%"),
                    new XAttribute("color-interpolation-filters", blur.SvgLinearRgb == true ? "linearRGB" : "sRGB"),
                    new XElement(Svg + "feGaussianBlur", new XAttribute("stdDeviation", blur.Radius))));
                node.SetAttributeValue("filter", $"url(#{id})");
                count--;
            }
            foreach (var child in layer.Children.Take(count))
            {
                if (layer.SvgCoverage is { } coverage && child.Id == coverage.Child)
                {
                    if (child.Visible && !WriteMask(child, node, coverage)) return false;
                }
                else if (!Write(child, node)) return false;
            }
            return true;
        }
        if (!layer.HasPixels) return false;
        var pixels = layer.SourceSize;
        var m = layer.Matrix;
        if (m.Persp0 != 0 || m.Persp1 != 0)
        {
            // Corner storage can introduce a tiny projective term on small rotated paths.
            // Only recover an affine transform when it agrees across the whole layer.
            var origin = m.MapPoint(0, 0);
            var u = (m.MapPoint(pixels.Width, 0) - origin);
            var v = (m.MapPoint(0, pixels.Height) - origin);
            var affine = new SKMatrix(u.X / pixels.Width, v.X / pixels.Height, origin.X,
                u.Y / pixels.Width, v.Y / pixels.Height, origin.Y, 0, 0, 1);
            foreach (var point in new[] { new SKPoint(pixels.Width, pixels.Height), new SKPoint(pixels.Width / 2f, pixels.Height / 2f) })
                if (!((m.MapPoint(point) - affine.MapPoint(point)).Length < .001f)) return false;
            m = affine;
        }
        node.SetAttributeValue("transform", FormattableString.Invariant(
            $"matrix({m.ScaleX} {m.SkewY} {m.SkewX} {m.ScaleY} {m.TransX} {m.TransY})"));
        if (layer.VectorMaskEnabled && layer.VectorMask is { } mask)
        {
            using var clip = mask.Build(pixels.Width, pixels.Height, closedOnly: false, straightEdges: true);
            WriteClip(node, clip, mask.EvenOdd);
        }
        if (layer.Shape is { } style && EditorSession.EditableShapePath(layer) is { } path)
        {
            node.Name = Svg + "path";
            // An editing frame can include padding or an offset unrelated to the ink bounds.
            // Other readers use the standard path and transform unchanged.
            node.SetAttributeValue("data-layka-frame", FormattableString.Invariant($"{pixels.Width} {pixels.Height}"));
            using var outline = path.Build(pixels.Width, pixels.Height, closedOnly: false, straightEdges: true);
            node.SetAttributeValue("d", PathData(outline));
            if (path.EvenOdd) node.SetAttributeValue("fill-rule", "evenodd");
            if (!style.FillEnabled) node.SetAttributeValue("fill", "none");
            else if (!Paint(node, "fill", style.Fill, style.FillGradient, pixels)) return false;
            if (style.StrokeEnabled && style.Stroke is { } stroke && style.StrokeWidth > 0)
            {
                if (!Paint(node, "stroke", stroke, style.StrokeGradient, pixels)) return false;
                var options = style.StrokeOptions ?? new VectorStroke();
                if (options.Profile != StrokeProfile.Uniform || options.Position != StrokePosition.Center ||
                    options.Start != StrokeMarker.None || options.End != StrokeMarker.None) return false;
                node.SetAttributeValue("stroke-width", style.StrokeWidth);
                var cap = options.Cap ?? (style.RoundCaps ? StrokeCap.Round : StrokeCap.Butt);
                node.SetAttributeValue("stroke-linecap", cap.ToString().ToLowerInvariant());
                node.SetAttributeValue("stroke-linejoin", options.Join.ToString().ToLowerInvariant());
                if (options.MiterAngle != 29)
                    node.SetAttributeValue("stroke-miterlimit", 1 / Math.Sin(options.MiterAngle * Math.PI / 360));
                if (style.Dash is { } dash)
                {
                    var factor = dash.Relative ? style.StrokeWidth : 1;
                    node.SetAttributeValue("stroke-dasharray", string.Join(" ", dash.Intervals.Select(n =>
                        (n * factor).ToString(CultureInfo.InvariantCulture))));
                    node.SetAttributeValue("stroke-dashoffset", dash.Offset);
                }
            }
        }
        else if (layer.Text is { } text)
        {
            if (text.Path != null || text.IsVertical || text.HasGradients || text.ColorRuns?.Count > 0 ||
                text.FontRuns?.Count > 0 || text.FormatRuns?.Count > 0 || text.SizeRuns?.Count > 0 ||
                text.Type != Typography.Default) return false;
            var layout = new TextLayout(text);
            var line = layout.Lines[0];
            node.Name = Svg + "text";
            node.SetAttributeValue("x", line.X);
            node.SetAttributeValue("y", line.Baseline);
            node.SetAttributeValue("font-size", text.Size);
            node.SetAttributeValue("font-family", text.FontFamily);
            node.SetAttributeValue("font-weight", text.FontStyle?.Weight ?? (text.Bold ? 700 : 400));
            if (text.Italic) node.SetAttributeValue("font-style", "italic");
            node.SetAttributeValue("font-kerning", text.Kerning ? "normal" : "none");
            if (text.Tracking != 0) node.SetAttributeValue("letter-spacing", text.Tracking);
            Solid(node, "fill", new SKColor(text.Color));
            if (text.FontSource is { } source) fonts.UnionWith(source.FontDefinitions(text.FontFamily));
            node.SetAttributeValue(XNamespace.Xml + "space", "preserve");
            if (layout.Lines.Count == 1) node.Value = text.Text;
            else
                foreach (var row in layout.Lines)
                    node.Add(new XElement(Svg + "tspan", new XAttribute("x", row.X), new XAttribute("y", row.Baseline),
                        layout.Text[row.Start..row.End]));
        }
        else if (layer.Shape == null)
        {
            node.Name = Svg + "image";
            node.SetAttributeValue("width", pixels.Width);
            node.SetAttributeValue("height", pixels.Height);
            using var display = Pixels.DisplayCopy(layer.Pixels!);
            node.SetAttributeValue("href", "data:image/png;base64," + Convert.ToBase64String(ImageFiles.Encode(display, ExportFormat.Png)));
        }
        else return false;
        return true;
    }

    private void WriteClip(XElement node, SKPath clip, bool evenOdd)
    {
        var id = $"clip{++sequence}";
        definitions.Add(new XElement(Svg + "clipPath", new XAttribute("id", id),
            new XElement(Svg + "path", new XAttribute("d", PathData(clip)),
                new XAttribute("clip-rule", evenOdd ? "evenodd" : "nonzero"))));
        node.SetAttributeValue("clip-path", $"url(#{id})");
    }

    // Skia's compact SVG formatter rounds coordinates. Preserve every float on editable paths.
    private static string PathData(SKPath path)
    {
        using var iterator = path.CreateRawIterator();
        var points = new SKPoint[4];
        var data = new StringBuilder();
        SKPoint start = default;
        var closingLine = -1;
        void Point(SKPoint p) => data.Append(CultureInfo.InvariantCulture, $" {p.X:R} {p.Y:R}");
        while (true)
        {
            var verb = iterator.Next(points);
            if (verb == SKPathVerb.Close && closingLine >= 0) data.Length = closingLine;
            closingLine = -1;
            switch (verb)
            {
                case SKPathVerb.Move: start = points[0]; data.Append('M'); Point(points[0]); break;
                case SKPathVerb.Line:
                    if (points[1] == start) closingLine = data.Length;
                    data.Append('L'); Point(points[1]); break;
                case SKPathVerb.Quad: data.Append('Q'); Point(points[1]); Point(points[2]); break;
                case SKPathVerb.Cubic: data.Append('C'); Point(points[1]); Point(points[2]); Point(points[3]); break;
                case SKPathVerb.Close: data.Append('Z'); break;
                case SKPathVerb.Done: return data.ToString();
                default: return path.ToSvgPathData();
            }
        }
    }

    private static void Solid(XElement element, string key, SKColor color)
    {
        element.SetAttributeValue(key, $"#{color.Red:x2}{color.Green:x2}{color.Blue:x2}");
        if (color.Alpha < 255) element.SetAttributeValue(key == "stop-color" ? "stop-opacity" : key + "-opacity", color.Alpha / 255d);
    }

    private bool Paint(XElement element, string key, uint color, VectorGradient? gradient, SKSizeI pixels)
    {
        if (gradient == null) { Solid(element, key, new SKColor(color)); return true; }
        if (gradient.Angular || gradient.Perceptual || gradient.Endpoints is not { } ends) return false;
        var id = $"paint{++sequence}";
        var paint = new XElement(Svg + (gradient.Radial ? "radialGradient" : "linearGradient"),
            new XAttribute("id", id), new XAttribute("gradientUnits", "userSpaceOnUse"));
        if (gradient.Spread != GradientSpread.Pad)
            paint.SetAttributeValue("spreadMethod", gradient.Spread == GradientSpread.Repeat ? "repeat" : "reflect");
        var (from, to) = ends.InPixels(pixels.Width, pixels.Height);
        if (gradient.Radial)
        {
            var u = to - from;
            var radius = u.Length;
            if (radius <= 0) return false;
            var hasMinor = gradient.MinorX != null && gradient.MinorY != null;
            var v = hasMinor
                ? new SKPoint((float)(gradient.MinorX!.Value * pixels.Width), (float)(gradient.MinorY!.Value * pixels.Height))
                : new SKPoint(-u.Y, u.X);
            var hasFocal = gradient.FocalX != null || gradient.FocalY != null || gradient.FocalRadius > 0;
            var focal = hasFocal
                ? new SKPoint((float)((gradient.FocalX ?? ends.FromX) * pixels.Width), (float)((gradient.FocalY ?? ends.FromY) * pixels.Height))
                : from;
            paint.SetAttributeValue("cx", from.X); paint.SetAttributeValue("cy", from.Y); paint.SetAttributeValue("r", radius);
            if (hasMinor)
            {
                // The two axes of the ellipse are the columns of its unit-circle map.
                // Avoid a second normalization and a large translation cancellation.
                var a = u.X; var b = u.Y; var c = v.X; var d = v.Y;
                paint.SetAttributeValue("cx", 0); paint.SetAttributeValue("cy", 0); paint.SetAttributeValue("r", 1);
                paint.SetAttributeValue("gradientTransform", FormattableString.Invariant($"matrix({a} {b} {c} {d} {from.X} {from.Y})"));
                if (hasFocal)
                {
                    var dx = focal.X - from.X; var dy = focal.Y - from.Y;
                    var det = a * d - b * c;
                    if (Math.Abs(det) < 1e-7f) return false;
                    var localX = (d * dx - c * dy) / det;
                    var localY = (-b * dx + a * dy) / det;
                    if (!float.IsFinite(localX) || !float.IsFinite(localY)) return false;
                    paint.SetAttributeValue("fx", localX); paint.SetAttributeValue("fy", localY);
                    if (gradient.FocalRadius > 0) paint.SetAttributeValue("fr", gradient.FocalRadius);
                }
            }
            else if (hasFocal)
            {
                paint.SetAttributeValue("fx", focal.X); paint.SetAttributeValue("fy", focal.Y);
                if (gradient.FocalRadius > 0) paint.SetAttributeValue("fr", gradient.FocalRadius * radius);
            }
        }
        else
        {
            paint.SetAttributeValue("x1", from.X); paint.SetAttributeValue("y1", from.Y);
            paint.SetAttributeValue("x2", to.X); paint.SetAttributeValue("y2", to.Y);
        }
        var ramp = gradient.Ramp;
        foreach (var position in ramp.Colors.Select(s => s.Position).Concat(ramp.Opacities.Select(s => s.Position)).Distinct().Order())
        {
            var stop = new XElement(Svg + "stop", new XAttribute("offset", position));
            Solid(stop, "stop-color", ramp.Sample(position));
            paint.Add(stop);
        }
        definitions.Add(paint);
        element.SetAttributeValue(key, $"url(#{id})");
        return true;
    }
}
