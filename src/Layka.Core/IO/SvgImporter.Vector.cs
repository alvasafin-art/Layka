using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Layka.Editing;
using Layka.Model;
using Layka.Text;
using SkiaSharp;

namespace Layka.IO;

public static partial class SvgImporter
{
    private const int MaxSvgCharacters = 8 * 1024 * 1024;
    private static readonly XNamespace SvgNamespace = "http://www.w3.org/2000/svg";

    /// <summary>Builds editable layers at the declared size or fitted to a placement viewport.</summary>
    public static Document? ReadVectors(Stream source, long budget = long.MaxValue, SKSizeI? fitting = null, double scale = 1)
    {
        return ReadVectors(SvgSource.Read(source), budget, fitting, scale);
    }

    public static Document? ReadVectors(SvgSource artwork, long budget, SKSizeI? fitting = null, double scale = 1)
    {
        using var source = artwork.OpenRead();
        using var reader = XmlReader.Create(source, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = MaxSvgCharacters
        });
        var root = XDocument.Load(reader).Root;
        if (root?.Name == "svg")
            foreach (var node in root.DescendantsAndSelf().Where(n => n.Name.Namespace == XNamespace.None))
                node.Name = SvgNamespace + node.Name.LocalName;
        if (root?.Name != SvgNamespace + "svg" || !ResolveStyles(root, artwork) || !ExpandInstances(root)) return null;
        var box = Values((string?)root.Attribute("viewBox"));
        if (box.Length is not (0 or 4) || box.Any(n => !float.IsFinite(n)) || box.Length == 4 && !(box[2] > 0 && box[3] > 0)) return null;
        float Dimension(string name, float fallback) => (string?)root.Attribute(name) is { } size && size.EndsWith('%')
            ? fallback * Fraction(size) : Length(root, name, fallback);
        var widthValue = Dimension("width", box.Length == 4 ? box[2] : 300);
        var heightValue = Dimension("height", box.Length == 4 ? box[3] : 150);
        if (!(widthValue > 0 && heightValue > 0) || !DocumentLimits.FitsSurface((long)Math.Ceiling(widthValue), (long)Math.Ceiling(heightValue)))
            return null;
        if (fitting is { } fit) scale *= Math.Min(fit.Width / (double)widthValue, fit.Height / (double)heightValue);
        long Extent(double value) => fitting == null ? (long)Math.Ceiling(value * scale) : Math.Max(1, (long)Math.Round(value * scale));
        if (!double.IsFinite(scale) || scale <= 0 || !DocumentLimits.FitsSurface(Extent(widthValue), Extent(heightValue)))
            throw new InvalidDataException("The fitted SVG exceeds the document size limit.");
        int width = (int)Extent(widthValue), height = (int)Extent(heightValue);
        budget = Math.Min(budget, DocumentLimits.DocumentPixelBudget) - (long)width * height;
        if (budget < 0) throw new InvalidDataException("The SVG exceeds the document memory limit.");
        var matrix = SKMatrix.Identity;
        if (box.Length == 4)
        {
            var ratio = (string?)root.Attribute("preserveAspectRatio");
            float sx = widthValue / box[2], sy = heightValue / box[3];
            if (ratio == "none") matrix = new(sx, 0, -box[0] * sx, 0, sy, -box[1] * sy, 0, 0, 1);
            else
            {
                var match = Regex.Match(ratio?.Trim() ?? "xMidYMid", @"^x(Min|Mid|Max)Y(Min|Mid|Max)(?:\s+(meet|slice))?$");
                if (!match.Success) return null;
                static float Align(string alignment) => alignment switch { "Min" => 0, "Max" => 1, _ => .5f };
                var factor = match.Groups[3].Value == "slice" ? Math.Max(sx, sy) : Math.Min(sx, sy);
                matrix = new(factor, 0, (widthValue - box[2] * factor) * Align(match.Groups[1].Value) - box[0] * factor,
                    0, factor, (heightValue - box[3] * factor) * Align(match.Groups[2].Value) - box[1] * factor, 0, 0, 1);
            }
        }

        // Resolve geometry in the initial user coordinate system, before fitting or group transforms.
        var viewportWidth = widthValue / matrix.ScaleX;
        var viewportHeight = heightValue / matrix.ScaleY;
        foreach (var element in root.Descendants())
        {
            if (element.Name.LocalName is not ("rect" or "circle" or "ellipse" or "line" or "text" or "image")) continue;
            foreach (var attribute in element.Attributes())
            {
                if (!attribute.Value.TrimEnd().EndsWith('%')) continue;
                var basis = attribute.Name.LocalName switch
                {
                    "x" or "cx" or "x1" or "x2" or "width" or "rx" => viewportWidth,
                    "y" or "cy" or "y1" or "y2" or "height" or "ry" => viewportHeight,
                    "r" => MathF.Sqrt((viewportWidth * viewportWidth + viewportHeight * viewportHeight) / 2),
                    _ => 0
                };
                if (basis == 0) continue;
                float resolved = basis * Fraction(attribute.Value.Trim());
                if (!float.IsFinite(resolved)) return null;
                attribute.Value = resolved.ToString("R", CultureInfo.InvariantCulture);
            }
        }
        matrix = matrix.PostConcat(SKMatrix.CreateScale((float)scale, (float)scale));
        var owned = new List<SKBitmap>();
        try
        {
            var doc = new Document(width, height);
            var count = 0;
            var gradients = root.Descendants().Where(e => e.Name.LocalName is "linearGradient" or "radialGradient" or "clipPath")
                .Where(element => element.Attribute("id") != null)
                .DistinctBy(element => (string)element.Attribute("id")!)
                .ToDictionary(element => (string)element.Attribute("id")!, StringComparer.Ordinal);
            if (!ReadElement(root, doc.Layers, new(), matrix, ref budget, ref count, owned, gradients, 0) || doc.Layers.Count == 0)
                return null;
            doc.SetActive(doc.Layers[^1].Id);
            owned.Clear();
            return doc;
        }
        finally { foreach (var pixels in owned) pixels.Dispose(); }
    }

    private sealed record Style(string Fill = "black", string Stroke = "none", string FillOpacity = "1",
        string StrokeOpacity = "1", string StrokeWidth = "1", string FillRule = "nonzero", string StrokeCap = "butt",
        string FontFamily = TextStyle.DefaultFontFamily, string FontSize = "16", string FontWeight = "normal",
        string FontStyle = "normal", string TextAnchor = "start", string StrokeJoin = "miter", string Color = "black", string LetterSpacing = "normal",
        string Dash = "none", string DashOffset = "0", string Miter = "4");

    private static bool ReadElement(XElement element, List<Layer> layers, Style inherited, SKMatrix parent,
        ref long budget, ref int count, List<SKBitmap> owned, IReadOnlyDictionary<string, XElement> gradients, int level)
    {
        if (element.Name.Namespace != SvgNamespace || level > 64 || ++count >= EditorSession.MaxLayers) return false;
        if (element.Attribute("clip-path") is { } clip && clip.Value != "none")
        {
            if (!clip.Value.StartsWith("url(#", StringComparison.Ordinal) || !clip.Value.EndsWith(')') ||
                !gradients.TryGetValue(clip.Value[5..^1], out var definition) || definition.Name != SvgNamespace + "clipPath" ||
                !TryTransform((string?)element.Attribute("transform"), out var localClip)) return false;
            var first = layers.Count;
            clip.Remove();
            if (!ReadElement(element, layers, inherited, parent, ref budget, ref count, owned, gradients, level + 1)) return false;
            return ApplyClip(definition, SKMatrix.Concat(parent, localClip), layers.Skip(first));
        }
        var kind = element.Name.LocalName;
        if (kind is "title" or "desc" or "metadata" or "defs" or "symbol" or "linearGradient" or "radialGradient" or "clipPath") return true;
        if (element.Attributes().Any(a => a.Name.LocalName is "mask" or "filter" or "vector-effect"
                or "marker-start" or "marker-mid" or "marker-end"))
            return false;
        string Get(string name, string fallback) => (string?)element.Attribute(name) ?? fallback;
        if (Get("display", "") == "none") return true;
        if (Get("visibility", "") is "hidden" or "collapse") return false;
        if (!TryTransform((string?)element.Attribute("transform"), out var local)) return false;
        var matrix = SKMatrix.Concat(parent, local);
        var opacity = Fraction(Get("opacity", "1"));
        if (!float.IsFinite(opacity) || opacity is < 0 or > 1) return false;
        var style = new Style(Get("fill", inherited.Fill), Get("stroke", inherited.Stroke),
            Get("fill-opacity", inherited.FillOpacity), Get("stroke-opacity", inherited.StrokeOpacity),
            Get("stroke-width", inherited.StrokeWidth), Get("fill-rule", inherited.FillRule), Get("stroke-linecap", inherited.StrokeCap),
            Get("font-family", inherited.FontFamily), Get("font-size", inherited.FontSize), Get("font-weight", inherited.FontWeight),
            Get("font-style", inherited.FontStyle), Get("text-anchor", inherited.TextAnchor),
            Get("stroke-linejoin", inherited.StrokeJoin), Get("color", inherited.Color), Get("letter-spacing", inherited.LetterSpacing),
            Get("stroke-dasharray", inherited.Dash), Get("stroke-dashoffset", inherited.DashOffset), Get("stroke-miterlimit", inherited.Miter));
        var name = (string?)element.Attribute("data-name") ?? (string?)element.Attribute("id") ?? kind;
        if (kind == "g" || kind == "svg" && level == 0)
        {
            var group = Layer.Group(name);
            group.Opacity = opacity;
            foreach (var child in element.Elements())
                if (!ReadElement(child, group.Children, style, matrix, ref budget, ref count, owned, gradients, level + 1)) return false;
            if (group.Children.Count > 0)
            {
                if (kind == "svg" && opacity == 1) layers.AddRange(group.Children);
                else layers.Add(group);
            }
            return true;
        }
        if (style.Fill.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) style = style with { Fill = style.Color };
        if (style.Stroke.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) style = style with { Stroke = style.Color };
        if (kind == "text" && element.HasElements)
        {
            // Positioned tspans (e.g. lines exported by design tools) inherit the block's paint.
            if (element.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value))) return false;
            var lines = Layer.Group(name);
            lines.Opacity = opacity;
            foreach (var span in element.Elements())
            {
                if (span.Name != SvgNamespace + "tspan" || span.HasElements ||
                    (span != element.Elements().First() && (span.Attribute("x") == null || span.Attribute("y") == null))) return false;
                foreach (var key in new[] { "x", "y" })
                    if (span.Attribute(key) == null) span.SetAttributeValue(key, (string?)element.Attribute(key));
                if (!ReadElement(span, lines.Children, style, matrix, ref budget, ref count, owned, gradients, level + 1)) return false;
            }
            if (lines.Children.Count != 0) layers.Add(lines);
            return true;
        }
        if (kind is "text" or "tspan")
            return ReadText(element, layers, style, matrix, opacity, name, gradients, ref budget, owned);
        if (kind == "image")
            return ReadEmbeddedImage(element, layers, matrix, opacity, name, ref budget, owned);

        using var path = Shape(element);
        if (path == null) return false;
        if (path.IsEmpty) return true;
        var ink = path.TightBounds;
        if (!Paint(style.Fill, style.FillOpacity, gradients, ink, out var fill, out var fillGradient)
            || !Paint(style.Stroke, style.StrokeOpacity, gradients, ink, out var stroke, out var strokeGradient)
            || style.FillRule is not ("nonzero" or "evenodd") || style.StrokeCap is not ("butt" or "round" or "square")
            || style.StrokeJoin is not ("miter" or "round" or "bevel")) return false;
        if (fill == null && stroke == null) return true;
        var strokeWidth = stroke == null ? 0 : Length(style.StrokeWidth);
        if (!float.IsFinite(strokeWidth) || strokeWidth < 0 || strokeWidth > 5000) return false;
        var bounds = ink;
        bounds.Inflate(strokeWidth / 2 + 1, strokeWidth / 2 + 1);
        if (!float.IsFinite(bounds.Left) || !float.IsFinite(bounds.Top) || !DocumentLimits.FitsSurface((long)Math.Ceiling(bounds.Width + 1), (long)Math.Ceiling(bounds.Height + 1))) return false;
        var rect = new SKRectI((int)MathF.Floor(bounds.Left), (int)MathF.Floor(bounds.Top), (int)MathF.Ceiling(bounds.Right), (int)MathF.Ceiling(bounds.Bottom));
        // Draw the live cache at placement resolution. A 24-unit icon on a large canvas must not
        // magnify a 24-pixel preview. The path and gradient coordinates are normalized to the box.
        var zoom = Math.Max(MathF.Sqrt(matrix.ScaleX * matrix.ScaleX + matrix.SkewY * matrix.SkewY),
            MathF.Sqrt(matrix.ScaleY * matrix.ScaleY + matrix.SkewX * matrix.SkewX));
        if (!float.IsFinite(zoom) || zoom <= 0 || zoom > DocumentLimits.MaxSide || strokeWidth * zoom > 5000) return false;
        var w = Math.Max(1, (long)Math.Round(rect.Width * (double)zoom));
        var h = Math.Max(1, (long)Math.Round(rect.Height * (double)zoom));
        if (!DocumentLimits.FitsSurface(w, h) || w * h > budget) throw new InvalidDataException("The SVG exceeds the document memory limit.");
        var geometry = VectorPath.FromOutline(path, rect, fill != null, style.FillRule == "evenodd");
        if (geometry == null || geometry.Nodes.Length > 4096) return false;
        StrokeDash? dash = null;
        if (style.Dash != "none")
        {
            var intervals = style.Dash.Split([',', ' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)
                .Select(item => (double)Length(item) * zoom).ToArray();
            if (intervals.Length % 2 != 0) intervals = [.. intervals, .. intervals];
            dash = new StrokeDash(intervals, Length(style.DashOffset) * zoom).Normalized();
            if (dash == null) return false;
        }
        var miter = Length(style.Miter);
        if (!float.IsFinite(miter) || miter < 1) return false;
        var shape = new ShapeStyle(ShapeKind.Path, fill ?? 0, 0)
        {
            Path = geometry, Dash = dash, FillEnabled = fill != null, Stroke = stroke, StrokeEnabled = strokeWidth > 0,
            StrokeWidth = strokeWidth * zoom, RoundCaps = style.StrokeCap == "round",
            StrokeOptions = strokeWidth > 0 && (style.StrokeJoin != "miter" || style.StrokeCap == "square" || miter != 4)
                ? new VectorStroke
                {
                    MiterAngle = 360 / Math.PI * Math.Asin(1 / miter),
                    Cap = style.StrokeCap switch { "square" => StrokeCap.Square, "round" => StrokeCap.Round, _ => StrokeCap.Butt },
                    Join = style.StrokeJoin switch { "round" => StrokeJoin.Round, "bevel" => StrokeJoin.Bevel, _ => StrokeJoin.Miter }
                } : null,
            FillGradient = fillGradient?.Invoke(rect), StrokeGradient = strokeGradient?.Invoke(rect)
        };
        var pixels = EditorSession.RenderShape(shape, (int)w, (int)h);
        owned.Add(pixels);
        budget -= w * h;
        var layer = Layer.Raster(name, pixels);
        layer.Shape = shape;
        layer.Opacity = opacity;
        var placement = SKMatrix.CreateScale((float)rect.Width / w, (float)rect.Height / h)
            .PostConcat(SKMatrix.CreateTranslation(rect.Left, rect.Top)).PostConcat(matrix);
        layer.Transform = LayerTransform.FromMatrix(placement, (int)w, (int)h);
        layers.Add(layer);
        return true;
    }

    private static bool ReadText(XElement element, List<Layer> layers, Style style, SKMatrix matrix, float opacity,
        string name, IReadOnlyDictionary<string, XElement> gradients, ref long budget, List<SKBitmap> owned)
    {
        if (element.Elements().Any() || style.Stroke != "none" ||
            element.Attributes().Any(a => a.Name.LocalName is "rotate" or "textLength" or "dominant-baseline" or "alignment-baseline"))
            return false;
        var preserve = element.AncestorsAndSelf().Attributes(XNamespace.Xml + "space").FirstOrDefault()?.Value == "preserve";
        var value = preserve ? Regex.Replace(element.Value, @"[\r\n\t]", " ") : Regex.Replace(element.Value, @"\s+", " ").Trim();
        if (value.Length == 0) return true;
        var size = Length(style.FontSize);
        var spacing = style.LetterSpacing.Trim();
        var tracking = spacing == "normal" ? 0 : spacing.EndsWith("em", StringComparison.Ordinal)
            ? Length(spacing[..^2]) * size : Length(spacing);
        if (!float.IsFinite(tracking) || tracking is < -100 or > 1000) return false;
        if (value.Length > TextStyle.MaxLength || !float.IsFinite(size) || size <= 0 || size > 4096 ||
            !Paint(style.Fill, style.FillOpacity, gradients, SKRect.Empty, out var fill, out var gradient) || gradient != null)
            return false;
        if (fill == null) return true;
        var bold = style.FontWeight is "bold" or "bolder";
        var weight = int.TryParse(style.FontWeight, out var number) ? number : bold ? 700 : 400;
        var italic = style.FontStyle is "italic" or "oblique";
        var text = new TextStyle
        {
            FontSource = element.AncestorsAndSelf().Select(x => x.Annotation<SvgSource>()).FirstOrDefault(x => x != null),
            FontStyle = new(Math.Clamp(weight, 1, 1000), 5, italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright),
            Text = value, Size = size, Tracking = tracking, Color = fill.Value,
            FontFamily = style.FontFamily.Split(',')[0].Trim(' ', '\'', '"'),
            Bold = weight >= 600, Italic = italic
        }.Clamped();
        var layout = new TextLayout(text);
        if (!DocumentLimits.FitsSurface(layout.Width, layout.Height) || (long)layout.Width * layout.Height > budget)
            throw new InvalidDataException("The SVG exceeds the document memory limit.");
        var line = layout.Lines[0];
        var anchor = style.TextAnchor switch { "middle" => line.VisibleWidth / 2, "end" => line.VisibleWidth, _ => 0 };
        var x = Length(element, "x", 0) + Length(element, "dx", 0) - line.X - anchor;
        var y = Length(element, "y", 0) + Length(element, "dy", 0) - line.Baseline;
        if (!float.IsFinite(x) || !float.IsFinite(y)) return false;
        var pixels = layout.Render();
        owned.Add(pixels);
        budget -= (long)pixels.Width * pixels.Height;
        var layer = Layer.Raster(name == "text" ? text.LayerName() : name, pixels);
        layer.Text = text;
        layer.Opacity = opacity;
        layer.Transform = LayerTransform.FromMatrix(SKMatrix.Concat(matrix, SKMatrix.CreateTranslation(x, y)), pixels.Width, pixels.Height);
        layers.Add(layer);
        return true;
    }

    private static bool ReadEmbeddedImage(XElement element, List<Layer> layers, SKMatrix matrix, float opacity,
        string name, ref long budget, List<SKBitmap> owned)
    {
        var reference = (string?)element.Attribute("href") ??
            (string?)element.Attribute(XName.Get("href", "http://www.w3.org/1999/xlink"));
        if (reference == null || reference.Length > MaxSvgCharacters) return false;
        var split = reference.IndexOf(',');
        if (split < 0 || reference[..split] is not ("data:image/png;base64" or "data:image/jpeg;base64" or "data:image/webp;base64"))
            return false;
        byte[] bytes;
        try { bytes = Convert.FromBase64String(reference[(split + 1)..]); }
        catch (FormatException) { return false; }
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec == null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp))
            return false;
        var info = codec.Info;
        if (!DocumentLimits.FitsSurface(info.Width, info.Height) || (long)info.Width * info.Height > budget)
            throw new InvalidDataException("The SVG exceeds the document memory limit.");
        var width = Length(element, "width", info.Width);
        var height = Length(element, "height", info.Height);
        var x = Length(element, "x", 0);
        var y = Length(element, "y", 0);
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0)
            return false;
        var sx = width / info.Width;
        var sy = height / info.Height;
        var aspect = (string?)element.Attribute("preserveAspectRatio");
        if (aspect is null or "xMidYMid" or "xMidYMid meet")
        {
            sx = sy = Math.Min(sx, sy);
            x += (width - info.Width * sx) / 2;
            y += (height - info.Height * sy) / 2;
        }
        else if (aspect != "none") return false;
        using var stream = new MemoryStream(bytes, writable: false);
        var pixels = ImageFiles.Load(stream, name, ColorDepth.Eight);
        owned.Add(pixels);
        budget -= (long)pixels.Width * pixels.Height;
        var layer = Layer.Raster(name, pixels);
        layer.Opacity = opacity;
        layer.Transform = LayerTransform.FromMatrix(SKMatrix.Concat(matrix, new SKMatrix(sx, 0, x, 0, sy, y, 0, 0, 1)), info.Width, info.Height);
        layers.Add(layer);
        return true;
    }

    private static bool ApplyClip(XElement definition, SKMatrix transform, IEnumerable<Layer> content)
    {
        if ((string?)definition.Attribute("clipPathUnits") is not (null or "userSpaceOnUse") ||
            !TryTransform((string?)definition.Attribute("transform"), out var clip)) return false;
        using var outline = new SKPath();
        foreach (var child in definition.Elements())
        {
            using var path = Shape(child);
            if (path == null || !TryTransform((string?)child.Attribute("transform"), out var local)) return false;
            path.Transform(SKMatrix.Concat(transform, SKMatrix.Concat(clip, local)));
            if ((string?)child.Attribute("clip-rule") == "evenodd") path.FillType = SKPathFillType.EvenOdd;
            if (outline.IsEmpty) { outline.AddPath(path); outline.FillType = path.FillType; }
            else if (!outline.Op(path, SKPathOp.Union, outline)) return false;
        }
        if (outline.IsEmpty) return false;
        foreach (var layer in Document.Flatten(content))
        {
            if (layer.Pixels is not { } pixels) continue;
            if (!layer.Matrix.TryInvert(out var inverse)) return false;
            using var local = new SKPath(outline);
            local.Transform(inverse);
            if (layer.VectorMask is { } existing)
            {
                using var other = existing.Build(pixels.Width, pixels.Height);
                if (!local.Op(other, SKPathOp.Intersect, local)) return false;
            }
            layer.VectorMask = VectorPath.FromOutline(local, pixels.Info.Rect, true, local.FillType == SKPathFillType.EvenOdd);
            if (layer.VectorMask == null || layer.VectorMask.Nodes.Length > 4096) return false;
        }
        return true;
    }

    private static SKPath? Shape(XElement element)
    {
        var kind = element.Name.LocalName;
        if (kind == "path") return SKPath.ParseSvgPathData((string?)element.Attribute("d") ?? "");
        var path = new SKPath();
        float N(string property) => Length(element, property, 0);
        switch (kind)
        {
            case "rect":
                var bounds = SKRect.Create(N("x"), N("y"), N("width"), N("height"));
                var rx = Length(element, "rx", N("ry"));
                var ry = Length(element, "ry", rx);
                path.AddRoundRect(bounds, rx, ry);
                break;
            case "circle":
                path.AddCircle(N("cx"), N("cy"), N("r"));
                break;
            case "ellipse":
                path.AddOval(SKRect.Create(N("cx") - N("rx"), N("cy") - N("ry"), 2 * N("rx"), 2 * N("ry")));
                break;
            case "line":
                path.MoveTo(N("x1"), N("y1")); path.LineTo(N("x2"), N("y2"));
                break;
            case "polygon":
            case "polyline":
                var points = Values((string?)element.Attribute("points"));
                if (points.Length is >= 4 and <= 16384 && points.Length % 2 == 0)
                    path.AddPoly(Enumerable.Range(0, points.Length / 2).Select(i => new SKPoint(points[2 * i], points[2 * i + 1])).ToArray(),
                        close: kind == "polygon");
                break;
            default:
                path.Dispose();
                return null;
        }
        return path;
    }

    private static bool Paint(string value, string alpha, IReadOnlyDictionary<string, XElement> gradients, SKRect ink,
        out uint? color, out Func<SKRectI, VectorGradient>? gradient)
    {
        gradient = null;
        if (!value.StartsWith("url(#", StringComparison.Ordinal) || !value.EndsWith(')'))
            return Color(value, alpha, out color);
        color = null;
        var opacity = Fraction(alpha);
        // Only follow local gradient references. Bound both cycles and deep chains.
        var chain = new List<XElement>();
        var id = value[5..^1];
        while (true)
        {
            if (chain.Count >= 16 || !gradients.TryGetValue(id, out var item) || chain.Contains(item) ||
                item.Name.LocalName is not ("linearGradient" or "radialGradient")) return false;
            chain.Add(item);
            var href = item.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value;
            if (href == null) break;
            if (!href.StartsWith('#')) return false;
            id = href[1..];
        }
        string? Attribute(string key) => chain.Select(e => (string?)e.Attribute(key)).FirstOrDefault(v => v != null);
        if (!TryTransform(Attribute("gradientTransform"), out var transform) || Attribute("spreadMethod") is not (null or "pad")
            || !float.IsFinite(opacity) || opacity is < 0 or > 1) return false;
        var units = Attribute("gradientUnits");
        if (units is not (null or "objectBoundingBox" or "userSpaceOnUse")) return false;
        var relative = units != "userSpaceOnUse";
        float Position(string attr, string defaultValue)
        {
            var raw = Attribute(attr) ?? defaultValue;
            return relative ? Fraction(raw) : Length(raw);
        }
        var radial = chain[0].Name.LocalName == "radialGradient";
        var start = radial ? new SKPoint(Position("cx", "50%"), Position("cy", "50%")) :
            new SKPoint(Position("x1", "0%"), Position("y1", "0%"));
        var end = radial ? new SKPoint(start.X + Position("r", "50%"), start.Y) :
            new SKPoint(Position("x2", "100%"), Position("y2", "0%"));
        if (radial && (Attribute("fx") != null || Attribute("fy") != null || Attribute("fr") != null)) return false;
        if (relative)
            transform = SKMatrix.Concat(new(ink.Width, 0, ink.Left, 0, ink.Height, ink.Top, 0, 0, 1), transform);
        var from = transform.MapPoint(start);
        var to = transform.MapPoint(end);
        // Project the gradient normal, not just its endpoints, through an affine transform.
        var delta = end - start;
        var across = transform.MapPoint(start + new SKPoint(-delta.Y, delta.X)) - from;
        var along = to - from;
        if (radial)
        {
            if (Math.Abs(across.Length - along.Length) > .001f ||
                Math.Abs(across.X * along.X + across.Y * along.Y) > .001f * across.Length * along.Length) return false;
        }
        else if (across.Length > 0)
        {
            var normal = new SKPoint(across.Y, -across.X);
            var factor = (along.X * normal.X + along.Y * normal.Y) / (normal.X * normal.X + normal.Y * normal.Y);
            to = from + new SKPoint(normal.X * factor, normal.Y * factor);
        }
        var x1 = from.X; var y1 = from.Y; var x2 = to.X; var y2 = to.Y;
        if (!(float.IsFinite(x1) && float.IsFinite(y1) && float.IsFinite(x2) && float.IsFinite(y2))) return false;
        var stops = chain.FirstOrDefault(e => e.HasElements)?.Elements().Take(65).ToArray() ?? [];
        if (stops.Length is < 2 or > 64) return false;
        var colors = new List<GradientColorStop>(stops.Length);
        var alphas = new List<GradientOpacityStop>(stops.Length);
        float last = 0;
        foreach (var stop in stops)
        {
            if (stop.Name != SvgNamespace + "stop") return false;
            string Get(string key, string fallback) => (string?)stop.Attribute(key) ?? fallback;
            var offset = Fraction((string?)stop.Attribute("offset") ?? "0");
            if (!float.IsFinite(offset) || !Color(Get("stop-color", "black"), Get("stop-opacity", "1"), out var stopColor)
                || stopColor is not { } rgba) return false;
            last = Math.Clamp(offset, last, 1);
            colors.Add(new(last, rgba | 0xFF000000));
            alphas.Add(new(last, (rgba >> 24) / 255.0 * opacity));
        }
        var ramp = new GradientRamp { Colors = colors.ToArray(), Opacities = alphas.ToArray() };
        color = 0xFFFFFFFF;
        gradient = rect => new(ramp, radial)
        {
            Endpoints = new((x1 - rect.Left) / rect.Width, (y1 - rect.Top) / rect.Height,
                (x2 - rect.Left) / rect.Width, (y2 - rect.Top) / rect.Height) { IsShapePaint = true }
        };
        return true;
    }

    private static float Fraction(string value) => value.EndsWith('%') ? Length(value[..^1]) / 100 : Length(value);

    private static bool Color(string value, string alpha, out uint? color)
    {
        color = null;
        value = value.Trim().ToLowerInvariant();
        if (value == "none") return true;
        if (value.Length > 0 && char.IsLetter(value[0]))
        {
            if (Enum.TryParse<System.Drawing.KnownColor>(value, true, out var known))
            {
                var named = System.Drawing.Color.FromKnownColor(known);
                if (!named.IsSystemColor) value = $"#{named.R:X2}{named.G:X2}{named.B:X2}{named.A:X2}";
            }
        }
        value = value switch { "black" => "#000000", "white" => "#ffffff", "red" => "#ff0000",
            "green" => "#008000", "blue" => "#0000ff", "transparent" => "#00000000", _ => value };
        // CSS places alpha last in #RGBA and #RRGGBBAA. SKColor expects it first.
        if (value.StartsWith('#') && value.Length is 5 or 9)
        {
            if (value.Length == 5) value = $"#{value[1]}{value[1]}{value[2]}{value[2]}{value[3]}{value[3]}{value[4]}{value[4]}";
            value = "#" + value[7..] + value[1..7];
        }
        var factor = Fraction(alpha);
        if (!float.IsFinite(factor) || factor is < 0 or > 1) return false;
        SKColor parsed;
        if ((value.StartsWith("rgb(", StringComparison.Ordinal) || value.StartsWith("rgba(", StringComparison.Ordinal)) && value.EndsWith(')'))
        {
            var parts = value[(value.IndexOf('(') + 1)..^1].Split([',', ' ', '/', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is not (3 or 4)) return false;
            var channels = parts.Select((s, i) => i == 3 || s.EndsWith('%') ? Fraction(s) : Length(s) / 255).ToArray();
            if (channels.Any(c => !float.IsFinite(c))) return false;
            byte Channel(int index) => (byte)Math.Round(255 * Math.Clamp(channels[index], 0, 1));
            parsed = new SKColor(Channel(0), Channel(1), Channel(2), channels.Length == 4 ? Channel(3) : (byte)255);
        }
        else if (!SKColor.TryParse(value, out parsed)) return false;
        color = (uint)parsed.WithAlpha((byte)Math.Round(parsed.Alpha * factor));
        return true;
    }

    private static float Length(XElement element, string name, float fallback) =>
        element.Attribute(name) is { } value ? Length(value.Value) : fallback;
    private static float Length(string value)
    {
        value = value.Trim();
        var units = value.Length < 2 ? "" : value[^2..];
        var factor = units switch { "px" => 1f, "pt" => 96f / 72, "pc" => 16f, "in" => 96f,
            "mm" => 96f / 25.4f, "cm" => 96f / 2.54f, _ => 0f };
        return float.TryParse(factor == 0 ? value : value[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var length)
            ? length * (factor == 0 ? 1 : factor) : float.NaN;
    }
    private static float[] Values(string? input) => Regex.Matches(input ?? "", @"[-+]?(?:\d*\.\d+|\d+\.?)(?:[eE][-+]?\d+)?")
        .Select(match => float.Parse(match.Value, CultureInfo.InvariantCulture)).ToArray();

    private static bool TryTransform(string? value, out SKMatrix matrix)
    {
        matrix = SKMatrix.Identity;
        if (string.IsNullOrWhiteSpace(value)) return true;
        const string pattern = @"([a-zA-Z]+)\s*\(([^)]*)\)";
        if (Regex.Replace(value, pattern, "").Trim(' ', ',', '\r', '\n', '\t').Length != 0) return false;
        foreach (Match match in Regex.Matches(value, pattern))
        {
            var a = Values(match.Groups[2].Value);
            if (a.Any(number => !float.IsFinite(number))) return false;
            SKMatrix? next = match.Groups[1].Value switch
            {
                "matrix" when a.Length == 6 => new(a[0], a[2], a[4], a[1], a[3], a[5], 0, 0, 1),
                "translate" when a.Length is 1 or 2 => SKMatrix.CreateTranslation(a[0], a.Length == 2 ? a[1] : 0),
                "scale" when a.Length is 1 or 2 => SKMatrix.CreateScale(a[0], a.Length == 2 ? a[1] : a[0]),
                "rotate" when a.Length == 1 => SKMatrix.CreateRotationDegrees(a[0]),
                "rotate" when a.Length == 3 => SKMatrix.CreateRotationDegrees(a[0], a[1], a[2]),
                "skewX" when a.Length == 1 => SKMatrix.CreateSkew(MathF.Tan(a[0] * MathF.PI / 180), 0),
                "skewY" when a.Length == 1 => SKMatrix.CreateSkew(0, MathF.Tan(a[0] * MathF.PI / 180)),
                _ => null
            };
            if (next is not { } transform || !transform.TryInvert(out _)) return false;
            matrix = SKMatrix.Concat(matrix, transform);
        }
        return true;
    }
}
