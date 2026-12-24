using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Layka.Editing;
using Layka.Model;
using Layka.Rendering;
using Layka.Text;
using SkiaSharp;

namespace Layka.IO;

/// <summary>Write live artwork in its current state. Original provider bytes are a separate action.</summary>
internal sealed class SvgExport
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
            layer.FilterSource != null || layer.Effects?.Visible() is { IsEmpty: false } || layer.FillOpacity != 1 ||
            layer.Blend is not (BlendMode.Normal or BlendMode.PassThrough) || !layer.BlendIf.IsIdentity ||
            layer.LayoutFrame != null || layer.SceneModel != null || layer.SceneDepth != null) return false;
        var node = new XElement(Svg + "g", new XAttribute("data-name", layer.Name));
        if (layer.Opacity < 1) node.SetAttributeValue("opacity", layer.Opacity);
        parent.Add(node);
        if (layer.IsGroup)
            return layer.VectorMask == null && layer.Children.All(child => Write(child, node));
        if (layer.Pixels is not { } pixels) return false;
        var m = layer.Matrix;
        if (m.Persp0 != 0 || m.Persp1 != 0) return false;
        node.SetAttributeValue("transform", FormattableString.Invariant(
            $"matrix({m.ScaleX} {m.SkewY} {m.SkewX} {m.ScaleY} {m.TransX} {m.TransY})"));
        if (layer.VectorMaskEnabled && layer.VectorMask is { } mask)
        {
            var id = $"clip{++sequence}";
            using var clip = mask.Build(pixels.Width, pixels.Height);
            definitions.Add(new XElement(Svg + "clipPath", new XAttribute("id", id),
                new XElement(Svg + "path", new XAttribute("d", PathData(clip)),
                    new XAttribute("clip-rule", mask.EvenOdd ? "evenodd" : "nonzero"))));
            node.SetAttributeValue("clip-path", $"url(#{id})");
        }
        if (layer.Shape is { } style && EditorSession.EditableShapePath(layer) is { } path)
        {
            node.Name = Svg + "path";
            using var outline = path.Build(pixels.Width, pixels.Height);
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
            using var display = Pixels.DisplayCopy(pixels);
            node.SetAttributeValue("href", "data:image/png;base64," + Convert.ToBase64String(ImageFiles.Encode(display, ExportFormat.Png)));
        }
        else return false;
        return true;
    }

    // Skia's compact SVG formatter rounds coordinates. Preserve every float on editable paths.
    private static string PathData(SKPath path)
    {
        using var iterator = path.CreateRawIterator();
        var points = new SKPoint[4];
        var data = new StringBuilder();
        void Point(SKPoint p) => data.Append(CultureInfo.InvariantCulture, $" {p.X:R} {p.Y:R}");
        while (true)
        {
            switch (iterator.Next(points))
            {
                case SKPathVerb.Move: data.Append('M'); Point(points[0]); break;
                case SKPathVerb.Line: data.Append('L'); Point(points[1]); break;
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

    private bool Paint(XElement element, string key, uint color, VectorGradient? gradient, SKBitmap pixels)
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
                // Local gradient space has its outer circle centred on `from` with `radius`. The
                // transform maps that circle onto the imported ellipse (u, v).
                var a = u.X / radius; var b = u.Y / radius; var c = v.X / radius; var d = v.Y / radius;
                var tx = from.X - (a * from.X + c * from.Y);
                var ty = from.Y - (b * from.X + d * from.Y);
                paint.SetAttributeValue("gradientTransform", FormattableString.Invariant($"matrix({a} {b} {c} {d} {tx} {ty})"));
                if (hasFocal)
                {
                    var dx = focal.X - from.X; var dy = focal.Y - from.Y;
                    var det = a * d - b * c;
                    if (Math.Abs(det) < 1e-7f) return false;
                    var localX = from.X + (d * dx - c * dy) / det;
                    var localY = from.Y + (-b * dx + a * dy) / det;
                    if (!float.IsFinite(localX) || !float.IsFinite(localY)) return false;
                    paint.SetAttributeValue("fx", localX); paint.SetAttributeValue("fy", localY);
                    if (gradient.FocalRadius > 0) paint.SetAttributeValue("fr", gradient.FocalRadius * radius);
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
