using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Layka.Model;
using SkiaSharp;

namespace Layka.IO;

public static partial class SvgImporter
{
    /// <summary>
    /// Rasterizes one self-contained SVG branch at its declared pixel size and returns PNG bytes.
    /// The importer uses this only for branches with features the native layer model cannot express;
    /// the rest of the document stays editable. When null is returned the branch is skipped.
    /// </summary>
    public delegate byte[]? SvgRasterizer(string svg, double scale);

    private sealed class ImportState
    {
        public required XElement Root { get; init; }
        public required SvgSource Artwork { get; init; }
        public required Dictionary<string, XElement> Definitions { get; init; }
        public required SvgRasterizer? Rasterizer { get; init; }
        public required string? BasePath { get; init; }
        public HashSet<XElement> ActiveMasks { get; } = [];
        public bool EditableOnly;
        public bool Approximate;
        public long Budget;
        public int Count;
        public int Nodes;
        public int EmbeddedBytes = MaxSvgCharacters;
        public List<SKBitmap> Owned { get; init; } = [];
        public int Width;
        public int Height;
        public float RootPixelWidth;
        public float RootPixelHeight;
        public string RootViewBox = "";
        public string RootAspect = "none";
    }

    // The only external dependency used for isolated branches is the configured ImageMagick, which
    // is already the renderer of last resort for whole documents. The temporary file lives only for
    // the duration of one Rasterize call and is always removed.
    private static byte[]? RasterizeBranchWithImageMagick(string svg, double scale)
    {
        if (ImageMagick.Current is not { } magick) return null;
        var path = Path.Combine(Path.GetTempPath(), "layka-branch-" + Guid.NewGuid().ToString("N") + ".svg");
        try
        {
            File.WriteAllText(path, svg, new UTF8Encoding(false));
            return magick.Rasterize(path, scale);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            try { File.Delete(path); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool IsVisibleLayer(Layer layer) => layer.IsGroup ? layer.Visible && layer.Children.Any(IsVisibleLayer) : layer.Visible;

    /// <summary>
    /// Last resort for one branch: render only that element and its subtree as a raster layer at its
    /// document position, or skip it when no rasterizer is configured. Other elements are untouched.
    /// </summary>
    private static bool RasterOrSkip(XElement element, List<Layer> layers, Style inherited, SKMatrix parent,
        Viewport viewport, ImportState state)
    {
        if (state.Rasterizer == null)
        {
            state.Approximate = true;
            return true;
        }
        var style = ReadStyle(element, inherited);
        if (style.Fill.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) style = style with { Fill = style.Color };
        if (style.Stroke.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) style = style with { Stroke = style.Color };
        if (Attr(element, "display", "").Trim().Equals("none", StringComparison.OrdinalIgnoreCase)) return true;
        if (!TryTransform((string?)element.Attribute("transform"), out var local)) return true;
        var opacity = Fraction(Attr(element, "opacity", "1"));
        if (!float.IsFinite(opacity) || opacity is < 0 or > 1) opacity = 1;
        var visible = style.Visibility.Trim().ToLowerInvariant() is not ("hidden" or "collapse");
        var name = (string?)element.Attribute("data-name") ?? (string?)element.Attribute("id") ?? element.Name.LocalName;
        if (element.Name == SvgNamespace + "svg" && element == state.Root)
        {
            local = SKMatrix.Identity;
            parent = SKMatrix.Identity;
        }
        var matrix = SKMatrix.Concat(parent, local);
        var bounds = SKRect.Empty;
        try { CollectGeometryBounds(element, inherited, parent, viewport, state, ref bounds, 0); }
        catch (Exception error) when (error is not OutOfMemoryException and not InvalidDataException) { return true; }
        if (bounds.IsEmpty) return true;
        ExpandBoundsForEffects(element, style, matrix, viewport, state, ref bounds);
        var left = (int)MathF.Floor(Math.Max(0, bounds.Left - 2));
        var top = (int)MathF.Floor(Math.Max(0, bounds.Top - 2));
        var right = (int)MathF.Ceiling(Math.Min(state.Width, bounds.Right + 2));
        var bottom = (int)MathF.Ceiling(Math.Min(state.Height, bounds.Bottom + 2));
        if (right <= left || bottom <= top) return true;
        int width = right - left, height = bottom - top;
        if (!DocumentLimits.FitsSurface(width, height)) return true;
        if ((long)width * height > state.Budget) throw new InvalidDataException("The SVG exceeds the document memory limit.");
        byte[]? png;
        try { png = state.Rasterizer(BuildBranchSvg(state, element, new SKRectI(left, top, right, bottom)), 1); }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException) { return true; }
        if (png == null || png.Length == 0) return true;
        SKBitmap pixels;
        try { pixels = ImageFiles.Load(new MemoryStream(png, writable: false), name, ColorDepth.Eight); }
        catch (Exception error) when (error is InvalidDataException or IOException or ArgumentException) { return true; }
        if (!DocumentLimits.FitsSurface(pixels.Width, pixels.Height)) { pixels.Dispose(); return true; }
        if ((long)pixels.Width * pixels.Height > state.Budget) { pixels.Dispose(); throw new InvalidDataException("The SVG exceeds the document memory limit."); }
        state.Owned.Add(pixels);
        state.Budget -= (long)pixels.Width * pixels.Height;
        var layer = Layer.Raster(name, pixels, left, top);
        layer.Opacity = opacity;
        layer.Visible = visible;
        layer.Blend = ReadBlend(element, false);
        layers.Add(layer);
        return true;
    }

    // Rebuilds a minimal SVG containing the original definitions and only the ancestor chain of the
    // selected element. The branch is drawn in a tight crop of the original viewport so its pixels
    // land at their document coordinates. Ancestor opacity, blend, filter, mask and clip stay in the
    // layer tree; the target's own filter/mask/clip are baked into the isolated raster.
    private static string BuildBranchSvg(ImportState state, XElement target, SKRectI rect)
    {
        var path = target.AncestorsAndSelf().Reverse().ToArray();
        if (path[0] != state.Root) path = [state.Root, .. path];
        var outer = new XElement(SvgNamespace + "svg",
            new XAttribute("width", rect.Width), new XAttribute("height", rect.Height),
            new XAttribute("viewBox", FormattableString.Invariant($"{rect.Left} {rect.Top} {rect.Width} {rect.Height}")),
            new XAttribute("preserveAspectRatio", "none"));
        var nested = new XElement(state.Root.Name);
        foreach (var attribute in state.Root.Attributes())
        {
            if (attribute.IsNamespaceDeclaration) continue;
            if (attribute.Name.LocalName is "width" or "height" or "viewBox" or "preserveAspectRatio" or "x" or "y" or
                "transform" or "style" or "opacity" or "filter" or "mask" or "clip-path" or "mix-blend-mode" or "visibility" or "display") continue;
            nested.SetAttributeValue(attribute.Name, attribute.Value);
        }
        nested.SetAttributeValue("width", state.RootPixelWidth.ToString("R", CultureInfo.InvariantCulture));
        nested.SetAttributeValue("height", state.RootPixelHeight.ToString("R", CultureInfo.InvariantCulture));
        nested.SetAttributeValue("viewBox", state.RootViewBox);
        nested.SetAttributeValue("preserveAspectRatio", state.RootAspect);
        if (path.Length == 1)
        {
            // The root itself is the unsupported branch: keep its filter/mask/clip on the rendered copy.
            foreach (var key in new[] { "filter", "mask", "clip-path" })
                if (state.Root.Attribute(key) is { } attribute) nested.SetAttributeValue(key, attribute.Value);
            foreach (var child in state.Root.Elements())
            {
                if (child.Name.LocalName is "defs" or "style" or "linearGradient" or "radialGradient" or "clipPath" or "mask" or "filter" or "pattern" or "marker" or "symbol") continue;
                nested.Add(CleanDefinitions(child));
            }
        }
        foreach (var child in state.Root.Elements())
        {
            if (path.Length > 1 && child == path[1]) continue;
            if (child.Name.LocalName is "defs" or "linearGradient" or "radialGradient" or "clipPath" or "mask" or "filter" or "pattern" or "marker" or "symbol")
                nested.Add(CleanDefinitions(child));
        }
        var fontFaces = string.Join("\n", state.Root.Descendants(SvgNamespace + "style").SelectMany(sheet =>
        {
            try { return StyleParser().ParseStyleSheet(sheet.Value).Rules.OfType<AngleSharp.Css.Dom.ICssFontFaceRule>().Select(rule => rule.CssText); }
            catch (Exception error) when (error is not OutOfMemoryException) { return []; }
        }));
        if (fontFaces.Length > 0) nested.Add(new XElement(SvgNamespace + "style", fontFaces));
        XElement ClonePath(int index)
        {
            var source = path[index];
            var isTarget = index == path.Length - 1;
            var clone = new XElement(source.Name);
            foreach (var attribute in source.Attributes())
            {
                if (attribute.IsNamespaceDeclaration) continue;
                var localName = attribute.Name.LocalName;
                if (localName == "style") continue;
                if (isTarget)
                {
                    if (localName is "opacity" or "mix-blend-mode" or "visibility") continue;
                }
                else if (localName is "opacity" or "filter" or "mask" or "clip-path" or "mix-blend-mode" or "visibility") continue;
                clone.SetAttributeValue(attribute.Name, attribute.Value);
            }
            if (index < path.Length - 1)
            {
                var next = path[index + 1];
                foreach (var child in source.Elements())
                    if (child == next) { clone.Add(ClonePath(index + 1)); break; }
            }
            else
            {
                foreach (var node in source.Nodes())
                {
                    if (node is XElement child) clone.Add(CleanDefinitions(child));
                    else if (node is XText text) clone.Add(new XText(text.Value));
                    else if (node is XCData cdata) clone.Add(new XCData(cdata.Value));
                }
            }
            return clone;
        }
        if (path.Length > 1) nested.Add(ClonePath(1));
        outer.Add(nested);
        return outer.ToString(SaveOptions.DisableFormatting);
    }

    private static XElement CleanDefinitions(XElement source)
    {
        var clone = new XElement(source);
        // HTML inside foreignObject keeps its own CSS: ResolveStyles only maps SVG
        // presentation properties, so removing style would strip the rendered look.
        static bool KeepsCss(XElement element) => element.Name.Namespace != SvgNamespace ||
            element.AncestorsAndSelf().Any(node => node.Name == SvgNamespace + "foreignObject");
        foreach (var style in clone.Descendants(SvgNamespace + "style").ToArray())
            if (!KeepsCss(style)) style.Remove();
        foreach (var element in clone.DescendantsAndSelf())
            if (!KeepsCss(element)) element.Attribute("style")?.Remove();
        return clone;
    }

    // Geometry bounds in document pixels. Used for crop rectangles and objectBoundingBox clip paths.
    private static void CollectGeometryBounds(XElement element, Style inherited, SKMatrix parent, Viewport viewport,
        ImportState state, ref SKRect bounds, int depth)
    {
        if (depth > 64 || element.Name.Namespace != SvgNamespace) return;
        var kind = element.Name.LocalName;
        if (kind is "title" or "desc" or "metadata" or "defs" or "symbol" or "linearGradient" or "radialGradient" or
            "clipPath" or "mask" or "filter" or "pattern" or "marker" or "style" or "script" or "animate" or
            "animateTransform" or "animateMotion" or "set" or "mpath" or "view") return;
        if (Attr(element, "display", "").Trim().Equals("none", StringComparison.OrdinalIgnoreCase)) return;
        var style = ReadStyle(element, inherited);
        if (!TryTransform((string?)element.Attribute("transform"), out var local)) return;
        var isRoot = element == state.Root;
        if (isRoot) local = SKMatrix.Identity;
        var matrix = SKMatrix.Concat(parent, local);
        SKMatrix childMatrix = matrix;
        Viewport childViewport = viewport;
        if (kind == "svg")
        {
            if (isRoot)
            {
                childMatrix = parent;
                childViewport = viewport;
            }
            else
            {
                var x = ResolveLength(element, "x", 0, true, viewport, style.EmSize);
                var y = ResolveLength(element, "y", 0, false, viewport, style.EmSize);
                var wAttr = element.Attribute("width");
                var hAttr = element.Attribute("height");
                var width = wAttr == null ? viewport.Width : ResolveLength(element, "width", 0, true, viewport, style.EmSize);
                var height = hAttr == null ? viewport.Height : ResolveLength(element, "height", 0, false, viewport, style.EmSize);
                if (!(float.IsFinite(width) && float.IsFinite(height) && width > 0 && height > 0)) return;
                var box = Values((string?)element.Attribute("viewBox"));
                if (box.Length is not (0 or 4) || box.Any(n => !float.IsFinite(n)) || box.Length == 4 && !(box[2] > 0 && box[3] > 0)) return;
                if (!ViewBoxMatrix(width, height, box, (string?)element.Attribute("preserveAspectRatio"), out var boxMatrix, out var childView)) return;
                var viewportMatrix = SKMatrix.Concat(matrix, SKMatrix.CreateTranslation(x, y));
                childMatrix = SKMatrix.Concat(viewportMatrix, boxMatrix);
                childViewport = childView;
                if (!Attr(element, "overflow", "hidden").Trim().Equals("visible", StringComparison.OrdinalIgnoreCase))
                {
                    using var clip = new SKPath();
                    clip.AddRect(new SKRect(0, 0, width, height));
                    clip.Transform(viewportMatrix);
                    var clipped = clip.TightBounds;
                    if (!clipped.IsEmpty) { if (bounds.IsEmpty) bounds = clipped; else bounds.Intersect(clipped); }
                }
            }
        }
        switch (kind)
        {
            case "g": case "a": case "switch": case "svg":
                foreach (var child in element.Elements()) CollectGeometryBounds(child, style, childMatrix, childViewport, state, ref bounds, depth + 1);
                return;
            case "path": case "rect": case "circle": case "ellipse": case "line": case "polygon": case "polyline":
                using (var path = Shape(element, viewport, style.EmSize))
                {
                    if (path == null || path.IsEmpty) return;
                    path.Transform(matrix);
                    var ink = path.TightBounds;
                    var stroke = style.Stroke.Trim();
                    var strokeWidth = 0f;
                    if (stroke.Length > 0 && !stroke.Equals("none", StringComparison.OrdinalIgnoreCase))
                    {
                        var raw = style.StrokeWidth;
                        strokeWidth = float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var plain) ? plain : Length(raw, style.EmSize);
                        if (!float.IsFinite(strokeWidth) || strokeWidth < 0) strokeWidth = 0;
                    }
                    if (strokeWidth > 0)
                    {
                        var scale = Math.Max(MathF.Sqrt(matrix.ScaleX * matrix.ScaleX + matrix.SkewY * matrix.SkewY),
                            MathF.Sqrt(matrix.ScaleY * matrix.ScaleY + matrix.SkewX * matrix.SkewX));
                        ink.Inflate(strokeWidth * scale / 2, strokeWidth * scale / 2);
                    }
                    Union(ref bounds, ink);
                }
                return;
            case "text":
                {
                    var size = style.EmSize;
                    var x = ResolveLength(element, "x", 0, true, viewport, style.EmSize);
                    var y = ResolveLength(element, "y", 0, false, viewport, style.EmSize);
                    if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(size) || size <= 0) return;
                    var value = Regex.Replace(element.Value, @"\s+", " ").Trim();
                    var lines = element.Elements(SvgNamespace + "tspan").Where(t => t.Attribute("x") != null || t.Attribute("y") != null).ToArray();
                    if (lines.Length > 0)
                    {
                        foreach (var line in lines)
                        {
                            var lx = ResolveLength(line, "x", x, true, viewport, style.EmSize);
                            var ly = ResolveLength(line, "y", y, false, viewport, style.EmSize);
                            var text = Regex.Replace(line.Value, @"\s+", " ").Trim();
                            AddTextEstimate(matrix, lx, ly, size, text, ref bounds);
                        }
                    }
                    else AddTextEstimate(matrix, x, y, size, value, ref bounds);
                }
                return;
            case "image": case "foreignObject":
                {
                    var x = ResolveLength(element, "x", 0, true, viewport, style.EmSize);
                    var y = ResolveLength(element, "y", 0, false, viewport, style.EmSize);
                    var wAttr = element.Attribute("width");
                    var hAttr = element.Attribute("height");
                    var width = ResolveLength(element, "width", 0, true, viewport, style.EmSize);
                    var height = ResolveLength(element, "height", 0, false, viewport, style.EmSize);
                    if (wAttr == null && kind == "foreignObject") width = viewport.Width - x;
                    if (hAttr == null && kind == "foreignObject") height = viewport.Height - y;
                    if (float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(width) && float.IsFinite(height) && width > 0 && height > 0)
                    {
                        var rect = new SKRect(x, y, x + width, y + height);
                        using var quad = new SKPath();
                        quad.AddRect(rect);
                        quad.Transform(matrix);
                        Union(ref bounds, quad.TightBounds);
                    }
                }
                return;
            case "tspan":
                foreach (var child in element.Elements()) CollectGeometryBounds(child, style, matrix, viewport, state, ref bounds, depth + 1);
                return;
            default:
                if (element.HasElements)
                    foreach (var child in element.Elements()) CollectGeometryBounds(child, style, matrix, viewport, state, ref bounds, depth + 1);
                return;
        }
    }

    private static void AddTextEstimate(SKMatrix matrix, float x, float y, float size, string value, ref SKRect bounds)
    {
        if (value.Length == 0) return;
        var width = Math.Min(value.Length, 500) * size * .62f;
        var rect = new SKRect(x, y - size, x + width, y + size * .35f);
        using var path = new SKPath();
        path.AddRect(rect);
        path.Transform(matrix);
        Union(ref bounds, path.TightBounds);
    }

    private static void Union(ref SKRect bounds, SKRect part)
    {
        if (part.IsEmpty) return;
        bounds = bounds.IsEmpty ? part : SKRect.Union(bounds, part);
    }

    private static void ExpandBoundsForEffects(XElement element, Style style, SKMatrix matrix, Viewport viewport, ImportState state, ref SKRect bounds)
    {
        var grow = 2f;
        var mask = Attr(element, "mask", "").Trim();
        if (mask.Length > 0 && !mask.Equals("none", StringComparison.OrdinalIgnoreCase) &&
            TryLocalReference(mask, out var maskId) && state.Definitions.TryGetValue(maskId, out var maskDefinition) &&
            maskDefinition.Name == SvgNamespace + "mask")
            grow += Math.Max(32, Math.Max(bounds.Width, bounds.Height) * .25f);
        var filter = Attr(element, "filter", "").Trim();
        if (filter.Length > 0 && !filter.Equals("none", StringComparison.OrdinalIgnoreCase) &&
            TryLocalReference(filter, out var filterId) && state.Definitions.TryGetValue(filterId, out var definition))
        {
            grow += Math.Max(24, Math.Max(bounds.Width, bounds.Height) * .2f);
            foreach (var primitive in definition.Descendants())
            {
                foreach (var name in new[] { "stdDeviation", "dx", "dy", "radius" })
                {
                    if (primitive.Attribute(name) is not { } raw) continue;
                    var values = Values(raw.Value);
                    if (values.Length == 1 && float.IsFinite(values[0])) grow += Math.Abs(values[0]) * 3;
                    else if (values.Length == 2 && values.All(float.IsFinite)) grow += Math.Max(Math.Abs(values[0]), Math.Abs(values[1])) * 3;
                }
            }
        }
        if (!float.IsFinite(grow)) grow = 32;
        bounds.Inflate(grow, grow);
    }

    private static bool TryLocalReference(string value, out string id)
    {
        id = "";
        if (!value.StartsWith("url(", StringComparison.OrdinalIgnoreCase)) return false;
        var start = value.IndexOf('#');
        var end = value.IndexOf(')', start + 1);
        if (start < 0 || end < 0) return false;
        id = value[(start + 1)..end].Trim().Trim('\'', '"');
        return id.Length > 0;
    }
}
