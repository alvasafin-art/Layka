using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Layka.Editing;
using Layka.Filters;
using Layka.Model;
using Layka.Text;
using SkiaSharp;

namespace Layka.IO;

public static partial class SvgImporter
{
    private const int MaxSvgCharacters = 8 * 1024 * 1024;
    private static readonly XNamespace SvgNamespace = "http://www.w3.org/2000/svg";

    /// <summary>Builds editable layers at the declared size or fitted to a placement viewport.</summary>
    public static Document? ReadVectors(Stream source, long budget = long.MaxValue, SKSizeI? fitting = null, double scale = 1,
        SvgRasterizer? rasterizer = null, string? basePath = null) =>
        ReadVectors(SvgSource.Read(source), budget, fitting, scale, rasterizer, basePath);

    public static Document? ReadVectors(SvgSource artwork, long budget = long.MaxValue, SKSizeI? fitting = null, double scale = 1,
        SvgRasterizer? rasterizer = null, string? basePath = null) =>
        ReadCore(artwork, budget, fitting, scale, rasterizer, basePath, false, out _);

    private static Document? ReadCore(SvgSource artwork, long budget, SKSizeI? fitting, double scale,
        SvgRasterizer? rasterizer, string? basePath, bool editableOnly, out bool approximate)
    {
        approximate = false;
        var root = ParseArtwork(artwork, basePath);
        if (root == null) return null;
        var box = Values((string?)root.Attribute("viewBox"));
        if (box.Length is not (0 or 4) || box.Any(n => !float.IsFinite(n)) || box.Length == 4 && !(box[2] > 0 && box[3] > 0)) return null;
        float Dimension(string name, float fallback) => (string?)root.Attribute(name) is { } size && size.Trim().EndsWith('%')
            ? fallback * Fraction(size) : Length(root, name, fallback);
        var widthValue = Dimension("width", box.Length == 4 ? box[2] : 300);
        var heightValue = Dimension("height", box.Length == 4 ? box[3] : 150);
        if (!(widthValue > 0 && heightValue > 0) || !DocumentLimits.FitsSurface((long)Math.Ceiling(widthValue), (long)Math.Ceiling(heightValue)))
            return null;
        if (fitting is { } fit) scale *= Math.Min(fit.Width / (double)widthValue, fit.Height / (double)heightValue);
        if (!double.IsFinite(scale) || scale <= 0) throw new InvalidDataException("The fitted SVG exceeds the document size limit.");
        long Extent(double value) => fitting == null ? (long)Math.Ceiling(value * scale) : Math.Max(1, (long)Math.Round(value * scale));
        if (!DocumentLimits.FitsSurface(Extent(widthValue), Extent(heightValue)))
            throw new InvalidDataException("The fitted SVG exceeds the document size limit.");
        int width = (int)Extent(widthValue), height = (int)Extent(heightValue);
        budget = Math.Min(budget, DocumentLimits.DocumentPixelBudget) - (long)width * height;
        if (budget < 0) throw new InvalidDataException("The SVG exceeds the document memory limit.");
        if (!ViewBoxMatrix(widthValue, heightValue, box, (string?)root.Attribute("preserveAspectRatio"), out var rootViewMatrix, out var rootViewport))
            return null;
        // Resolve preserveAspectRatio in the declared viewport, then map the complete
        // fractional artboard to its integral output surface without a second centering pass.
        var alignEdges = fitting == null && box.Length == 4 && widthValue >= 1 && heightValue >= 1 &&
            (widthValue != MathF.Truncate(widthValue) || heightValue != MathF.Truncate(heightValue));
        var rootMatrix = rootViewMatrix.PostConcat(alignEdges
            ? SKMatrix.CreateScale(width / widthValue, height / heightValue)
            : SKMatrix.CreateScale((float)scale, (float)scale));
        var definitions = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var element in root.Descendants())
            if ((string?)element.Attribute("id") is { Length: > 0 } id)
                definitions.TryAdd(id, element);
        var state = new ImportState
        {
            Root = root, Artwork = artwork, EditableOnly = editableOnly, Definitions = definitions, Rasterizer = rasterizer, BasePath = basePath,
            Budget = budget, Width = width, Height = height,
            RootPixelWidth = (float)(widthValue * scale), RootPixelHeight = (float)(heightValue * scale),
            RootViewBox = box.Length == 4
                ? FormattableString.Invariant($"{box[0]} {box[1]} {box[2]} {box[3]}")
                : FormattableString.Invariant($"0 0 {widthValue} {heightValue}"),
            RootAspect = box.Length == 4 ? (string?)root.Attribute("preserveAspectRatio") ?? "xMidYMid meet" : "none"
        };
        try
        {
            var doc = new Document(width, height);
            if (!ReadElement(root, doc.Layers, new Style(), rootMatrix, 0, rootViewport, state) || doc.Layers.Count == 0)
                return null;
            static bool TooDeep(IEnumerable<Layer> layers, int depth) =>
                depth > ProjectFile.MaxLayerDepth ? layers.Any() : layers.Any(l => l.IsGroup && TooDeep(l.Children, depth + 1));
            if (TooDeep(doc.Layers, 0) || doc.AllLayers().Take(EditorSession.MaxLayers + 1).Count() > EditorSession.MaxLayers)
                throw new InvalidDataException("The SVG exceeds the document layer limit.");
            approximate = state.Approximate;
            if (editableOnly)
                foreach (var layer in doc.Layers) layer.ArtworkSource = artwork;
            doc.SetActive(doc.Layers[^1].Id);
            var used = new HashSet<SKBitmap>(ReferenceEqualityComparer.Instance);
            foreach (var layer in doc.AllLayers())
            {
                if (layer.Shape != null || layer.Text != null) layer.SvgVector = true;
                if (layer.CachedPixels is { } pixels) used.Add(pixels);
            }
            foreach (var pixels in state.Owned) if (!used.Contains(pixels)) pixels.Dispose();
            state.Owned.Clear();
            return doc;
        }
        finally
        {
            foreach (var pixels in state.Owned) pixels.Dispose();
            state.Owned.Clear();
        }
    }

    private static XElement? ParseArtwork(SvgSource artwork, string? basePath)
    {
        using var source = artwork.OpenRead();
        XDocument parsed;
        try
        {
            using var reader = XmlReader.Create(source, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = MaxSvgCharacters
            });
            parsed = XDocument.Load(reader);
        }
        catch (Exception error) when (error is XmlException or InvalidOperationException) { return null; }
        var root = parsed.Root;
        if (root?.Name == "svg")
            foreach (var node in root.DescendantsAndSelf().Where(n => n.Name.Namespace == XNamespace.None))
                node.Name = SvgNamespace + node.Name.LocalName;
        if (root?.Name != SvgNamespace + "svg") return null;
        try
        {
            if (!ResolveStyles(root, artwork) || !ExpandInstances(root, basePath)) return null;
        }
        catch (Exception error) when (error is not OutOfMemoryException and not InvalidDataException) { return null; }
        return root;
    }

    private static bool ReadElement(XElement element, List<Layer> layers, Style inherited, SKMatrix parent, int level,
        Viewport viewport, ImportState state)
    {
        if (element.Name.Namespace != SvgNamespace) return true;
        if (level > ProjectFile.MaxLayerDepth || ++state.Count > EditorSession.MaxLayers) return false;
        XElement? Reference(string attribute, string type)
        {
            if (TryLocalReference(Attr(element, attribute, "").Trim(), out var id) &&
                state.Definitions.TryGetValue(id, out var definition) && definition.Name == SvgNamespace + type)
                return definition;
            return null;
        }
        var clip = Reference("clip-path", "clipPath");
        var mask = Reference("mask", "mask");
        var filter = Reference("filter", "filter");
        if (clip == null && mask == null && filter == null)
            return ReadElementCore(element, layers, inherited, parent, level, viewport, state);

        if (!TryTransform((string?)element.Attribute("transform"), out var local))
            return RasterOrSkip(element, layers, inherited, parent, viewport, state);
        var matrix = SKMatrix.Concat(parent, local);
        var style = ReadStyle(element, inherited);
        var blur = GaussianBlur(filter, matrix);
        var needsGraph = filter != null && blur == null &&
            (PlanFilter(element, style, matrix, state, out _) == FilterPlan.Raster ||
             element.Descendants().Count(e => e.Name.LocalName is "rect" or "circle" or "ellipse" or "path" or "line" or
                 "polygon" or "polyline" or "text" or "image") > 1);
        var box = mask != null || needsGraph || clip != null && Attr(clip, "clipPathUnits", "") == "objectBoundingBox"
            ? LocalClipBounds(element, style, viewport, state) : null;
        var graph = needsGraph ? ReadFilter(filter!, matrix, box, viewport) : null;
        var temp = new List<Layer>();
        if (!ReadElementCore(element, temp, inherited, parent, level, viewport, state, blur != null || graph != null)) return false;
        if (temp.Count == 0) return true;

        // Layer styles render on individual layers. A design tool often wraps the
        // filtered shape in one or more otherwise empty groups.
        if (temp is [{ IsGroup: true, Effects.Shadow: not null } wrapper])
        {
            var leaf = wrapper;
            while (leaf.IsGroup && leaf.Children is [{ Opacity: 1, Effects: null } only]) leaf = only;
            if (!leaf.IsGroup)
            {
                leaf.Effects = wrapper.Effects;
                wrapper.Effects = null;
            }
            else
            {
                wrapper.Effects = null;
                state.Approximate = true;
            }
        }
        if (blur != null || graph != null)
        {
            // Isolate the adjustment so it never samples earlier siblings or blurs the background.
            if ((state.Count += 2) > EditorSession.MaxLayers) return false;
            var group = Layer.Group(Attr(element, "data-name", Attr(element, "id", element.Name.LocalName)));
            group.Blend = ReadBlend(element, false);
            group.Opacity = Fraction(Attr(element, "opacity", "1"));
            group.Visible = temp.Any(IsVisibleLayer);
            group.Children.AddRange(temp);
            if (blur != null) group.Children.Add(Layer.ForAdjustment(blur));
            if (graph != null)
            {
                var origin = SvgFilter.Origin(group);
                group.SvgFilter = graph with { X = graph.X - origin.X, Y = graph.Y - origin.Y };
            }
            temp = [group];
        }
        var clipped = clip == null || ApplyClip(clip, matrix, box, style, viewport, state, temp);
        var masked = mask == null || ApplyMask(mask, matrix, box, viewport, state, temp, level, NeedsCompositeMask(temp));
        if (!masked || !clipped)
        {
            if (!state.EditableOnly) return RasterOrSkip(element, layers, inherited, parent, viewport, state);
            state.Approximate = true;
        }
        layers.AddRange(temp);
        return true;
    }

    private static GaussianBlurAdjustment? GaussianBlur(XElement? filter, SKMatrix matrix)
    {
        if (filter == null || Attr(filter, "primitiveUnits", "") == "objectBoundingBox" ||
            filter.Elements().Take(2).ToArray() is not [var primitive] || primitive.Name != SvgNamespace + "feGaussianBlur" ||
            Attr(primitive, "in", "SourceGraphic") != "SourceGraphic") return null;
        var values = Values((string?)primitive.Attribute("stdDeviation"));
        if (values.Length is < 1 or > 2 || values.Any(v => !float.IsFinite(v) || v < 0)) return null;
        var sx = new SKPoint(matrix.ScaleX, matrix.SkewY).Length * values[0];
        var sy = new SKPoint(matrix.SkewX, matrix.ScaleY).Length * values[^1];
        if (!float.IsFinite(sy) || Math.Abs(sx - sy) > .001f || !float.IsFinite(sx) || sx > GaussianBlurAdjustment.MaxRadius) return null;
        var space = primitive.AncestorsAndSelf().Attributes("color-interpolation-filters").FirstOrDefault()?.Value;
        return new GaussianBlurAdjustment { Radius = sx, SvgLinearRgb = space != "sRGB" };
    }

    private static bool ReadElementCore(XElement element, List<Layer> layers, Style inherited, SKMatrix parent, int level,
        Viewport viewport, ImportState state, bool isolatedFilter = false)
    {
        var kind = element.Name.LocalName;
        if (kind is "title" or "desc" or "metadata" or "defs" or "symbol" or "linearGradient" or "radialGradient" or
            "clipPath" or "mask" or "filter" or "pattern" or "meshgradient" or "marker" or "style" or "script" or "font" or
            "font-face" or "view" or "animate" or "animateTransform" or "animateMotion" or "set" or "mpath" or "cursor" or
            "color-profile") return true;
        if (Attr(element, "display", "").Trim().Equals("none", StringComparison.OrdinalIgnoreCase)) return true;
        var isRoot = kind == "svg" && level == 0;
        if (!TryTransform((string?)element.Attribute("transform"), out var local))
            return RasterOrSkip(element, layers, inherited, parent, viewport, state);
        var matrix = SKMatrix.Concat(parent, local);
        var style = ReadStyle(element, inherited);
        var opacity = Fraction(Attr(element, "opacity", "1"));
        if (!float.IsFinite(opacity) || opacity is < 0 or > 1)
            return RasterOrSkip(element, layers, inherited, parent, viewport, state);
        var visible = ReadVisibility(style);
        var name = (string?)element.Attribute("data-name") ?? (string?)element.Attribute("id") ?? kind;
        var isContainer = kind is "g" or "a" or "switch" || kind == "svg";
        var blend = ReadBlend(element, isContainer);
        LayerEffects? effects = null;
        if (isolatedFilter)
        {
            blend = isContainer ? BlendMode.PassThrough : BlendMode.Normal;
            opacity = 1;
        }
        else if (PlanFilter(element, style, matrix, state, out effects) == FilterPlan.Raster)
        {
            if (!state.EditableOnly) return RasterOrSkip(element, layers, inherited, parent, viewport, state);
            state.Approximate = true;
        }

        if (isRoot)
        {
            var needsGroup = opacity != 1 || effects != null || HasBlend(element) || Attr(element, "visibility", "").Trim().ToLowerInvariant() is "hidden" or "collapse";
            var children = needsGroup ? new List<Layer>() : layers;
            foreach (var child in element.Elements())
                if (!ReadElement(child, children, style, matrix, level + 1, viewport, state)) return false;
            if (needsGroup && children.Count > 0)
            {
                var rootGroup = Layer.Group(name == "svg" ? "SVG" : name);
                rootGroup.Opacity = opacity;
                rootGroup.Blend = blend;
                rootGroup.Effects = effects;
                rootGroup.Children.AddRange(children);
                rootGroup.Visible = children.Any(IsVisibleLayer);
                layers.Add(rootGroup);
            }
            return true;
        }
        if (kind == "svg")
        {
            var x = ResolveLength(element, "x", 0, true, viewport, style.EmSize);
            var y = ResolveLength(element, "y", 0, false, viewport, style.EmSize);
            var width = element.Attribute("width") == null ? viewport.Width : ResolveLength(element, "width", 0, true, viewport, style.EmSize);
            var height = element.Attribute("height") == null ? viewport.Height : ResolveLength(element, "height", 0, false, viewport, style.EmSize);
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(width) || !float.IsFinite(height)) return true;
            if (!(width > 0 && height > 0)) return true;
            var box = Values((string?)element.Attribute("viewBox"));
            if (box.Length is not (0 or 4) || box.Any(n => !float.IsFinite(n)) || box.Length == 4 && !(box[2] > 0 && box[3] > 0))
                return RasterOrSkip(element, layers, inherited, parent, viewport, state);
            if (!ViewBoxMatrix(width, height, box, (string?)element.Attribute("preserveAspectRatio"), out var boxMatrix, out var childViewport))
                return RasterOrSkip(element, layers, inherited, parent, viewport, state);
            var viewportDoc = SKMatrix.Concat(matrix, SKMatrix.CreateTranslation(x, y));
            var childMatrix = SKMatrix.Concat(viewportDoc, boxMatrix);
            var group = Layer.Group(name);
            group.Opacity = opacity;
            group.Blend = blend;
            group.Effects = effects;
            foreach (var child in element.Elements())
                if (!ReadElement(child, group.Children, style, childMatrix, level + 1, childViewport, state)) return false;
            if (!Attr(element, "overflow", "hidden").Trim().Equals("visible", StringComparison.OrdinalIgnoreCase))
            {
                using var clip = new SKPath();
                clip.AddRect(new SKRect(0, 0, width, height));
                clip.Transform(viewportDoc);
                if (!ApplyOutlineMask(clip, group.Children, state))
                {
                    RasterOrSkip(element, layers, inherited, parent, viewport, state);
                    return true;
                }
            }
            if (group.Children.Count > 0)
            {
                group.Visible = group.Children.Any(IsVisibleLayer);
                layers.Add(group);
            }
            return true;
        }
        if (isContainer)
        {
            var group = Layer.Group(name);
            group.Opacity = opacity;
            group.Blend = blend;
            group.Effects = effects;
            foreach (var child in element.Elements())
                if (!ReadElement(child, group.Children, style, matrix, level + 1, viewport, state)) return false;
            if (group.Children.Count > 0)
            {
                group.Visible = group.Children.Any(IsVisibleLayer);
                layers.Add(group);
            }
            return true;
        }
        if (style.Fill.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) style = style with { Fill = style.Color };
        if (style.Stroke.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) style = style with { Stroke = style.Color };
        if (kind is "path" or "rect" or "circle" or "ellipse" or "line" or "polygon" or "polyline")
        {
            using var path = Shape(element, viewport, style.EmSize);
            if (path == null) return RasterOrSkip(element, layers, inherited, parent, viewport, state);
            if (path.IsEmpty) return true;
            if (TryLocalReference(style.Fill, out var id) && state.Definitions.TryGetValue(id, out var pattern) &&
                pattern.Name == SvgNamespace + "pattern" &&
                TryPattern(pattern, path, style, matrix, opacity, name, visible, blend, effects, state, viewport, layers)) return true;
            bool HasMarker(string value) => TryLocalReference(value.Trim(), out var markerId) &&
                state.Definitions.TryGetValue(markerId, out var definition) && definition.Name == SvgNamespace + "marker";
            if (HasMarker(style.MarkerStart) || HasMarker(style.MarkerMid) || HasMarker(style.MarkerEnd))
            {
                var group = Layer.Group(name);
                if (TryAddShape(path, style, matrix, 1, kind, true, BlendMode.Normal, null, state, viewport, group.Children))
                {
                    group.Visible = visible;
                    group.Opacity = opacity;
                    group.Blend = blend;
                    group.Effects = effects;
                    if (!AddMarkers(path, style, matrix, level, viewport, state, group.Children)) state.Approximate = true;
                    if (group.Children.Count > 0) layers.Add(group);
                    return true;
                }
            }
            else if (TryAddShape(path, style, matrix, opacity, name, visible, blend, effects, state, viewport, layers, (string?)element.Attribute("data-layka-frame"))) return true;
            if (state.EditableOnly)
            {
                state.Approximate = true;
                // Keep the outline selectable even if the paint server is unsupported.
                var simple = new Style { Fill = style.Fill == "none" ? "none" : style.Color,
                    Stroke = style.Stroke == "none" ? "none" : style.Color, FillRule = style.FillRule };
                if (TryAddShape(path, simple, matrix, opacity, name, visible, blend, effects, state, viewport, layers)) return true;
            }
            return RasterOrSkip(element, layers, inherited, parent, viewport, state);
        }
        if (kind is "text" or "tspan")
        {
            if (ReadTextElement(element, layers, style, matrix, opacity, name, visible, blend, effects, state, viewport)) return true;
            return RasterOrSkip(element, layers, inherited, parent, viewport, state);
        }
        if (kind == "image")
        {
            if (ReadEmbeddedImage(element, style, matrix, opacity, name, visible, blend, effects, state, viewport, level, layers)) return true;
            return RasterOrSkip(element, layers, inherited, parent, viewport, state);
        }
        if (kind is "foreignObject" or "use" || element.HasElements)
            return RasterOrSkip(element, layers, inherited, parent, viewport, state);
        return true;
    }

    private static bool TryAddShape(SKPath path, Style style, SKMatrix matrix, float opacity, string name, bool visible,
        BlendMode blend, LayerEffects? effects, ImportState state, Viewport viewport, List<Layer> layers, string? localFrame = null)
    {
        var ink = path.TightBounds;
        // A horizontal or vertical path has zero area but still paints its stroke.
        if (ink.IsEmpty) style = style with { Fill = "none" };
        var fillStatus = Paint(style.Fill, style.FillOpacity, state.Definitions, ink, viewport, style.Color, out var fill, out var fillGradient);
        var strokeStatus = Paint(style.Stroke, style.StrokeOpacity, state.Definitions, ink, viewport, style.Color, out var stroke, out var strokeGradient);
        if (fillStatus != PaintStatus.Ok || strokeStatus != PaintStatus.Ok) return false;
        if (style.FillRule is not ("nonzero" or "evenodd") || style.StrokeCap is not ("butt" or "round" or "square") ||
            style.StrokeJoin is not ("miter" or "round" or "bevel")) return false;
        if (fill == null && stroke == null) return true;
        var strokeWidth = stroke == null ? 0 : viewport.StrokeLength(style.StrokeWidth, style.EmSize);
        if (strokeWidth == 0 && fill == null) return true;
        if (!float.IsFinite(strokeWidth) || strokeWidth < 0 || strokeWidth > 5000) return false;
        var zoom = Math.Max(MathF.Sqrt(matrix.ScaleX * matrix.ScaleX + matrix.SkewY * matrix.SkewY),
            MathF.Sqrt(matrix.ScaleY * matrix.ScaleY + matrix.SkewX * matrix.SkewX));
        if (!float.IsFinite(zoom) || zoom <= 0 || zoom > DocumentLimits.MaxSide) return false;
        var nonScaling = style.VectorEffect.Trim().Equals("non-scaling-stroke", StringComparison.OrdinalIgnoreCase);
        // Accept a local editing grid only if it still contains the actual path. Ignore
        // stale or out-of-budget hints, including when edited by another SVG producer.
        SKSizeI? frame = null;
        if (!nonScaling && localFrame is { Length: <= 16 } && localFrame.Split(' ') is [var sw, var sh] &&
            int.TryParse(sw, NumberStyles.None, CultureInfo.InvariantCulture, out int fw) &&
            int.TryParse(sh, NumberStyles.None, CultureInfo.InvariantCulture, out int fh) &&
            DocumentLimits.FitsSurface(fw, fh) && (long)fw * fh <= state.Budget &&
            ink.Left >= 0 && ink.Top >= 0 && ink.Right <= fw && ink.Bottom <= fh)
        {
            frame = new(fw, fh);
            zoom = 1;
        }
        var layerStrokeWidth = nonScaling ? strokeWidth : strokeWidth * zoom;
        if (!float.IsFinite(layerStrokeWidth) || layerStrokeWidth > 5000) return false;
        var bounds = ink;
        // Reserve room for stroke ink and antialiasing in the editable frame.
        var margin = stroke == null ? 1 : nonScaling ? strokeWidth / (2 * zoom) + 1 / zoom : strokeWidth / 2 + 1;
        bounds.Inflate(margin, margin);
        if (!float.IsFinite(bounds.Left) || !float.IsFinite(bounds.Top) || !float.IsFinite(bounds.Right) || !float.IsFinite(bounds.Bottom) ||
            !DocumentLimits.FitsSurface((long)Math.Ceiling(bounds.Width + 1), (long)Math.Ceiling(bounds.Height + 1))) return false;
        // Round the frame outwards without stretching the geometry to fit it. A single
        // unit scale keeps strokes and dash intervals isotropic at fractional viewBox scales.
        float left = MathF.Floor(bounds.Left), top = MathF.Floor(bounds.Top);
        var w = frame?.Width ?? Math.Max(1, (long)Math.Ceiling((MathF.Ceiling(bounds.Right) - left) * (double)zoom));
        var h = frame?.Height ?? Math.Max(1, (long)Math.Ceiling((MathF.Ceiling(bounds.Bottom) - top) * (double)zoom));
        if (!DocumentLimits.FitsSurface(w, h) || w * h > state.Budget) throw new InvalidDataException("The SVG exceeds the document memory limit.");
        var rect = frame.HasValue ? SKRect.Create(w, h) : SKRect.Create(left, top, w / zoom, h / zoom);
        if (!FiniteRect(rect)) return false;
        var geometry = VectorPath.FromOutline(path, rect, false, style.FillRule == "evenodd");
        if (geometry == null || geometry.Nodes.Length > DocumentLimits.MaxVectorNodesPerPath) return false;
        if ((long)state.Nodes + geometry.Nodes.Length > DocumentLimits.MaxVectorNodesPerDocument)
            throw new InvalidDataException("The SVG exceeds the document memory limit.");
        state.Nodes += geometry.Nodes.Length;
        StrokeDash? dash = null;
        if (style.Dash != "none" && style.Dash.Trim().Length > 0)
        {
            var dashScale = nonScaling ? 1 : zoom;
            var intervals = style.Dash.Split([',', ' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)
                .Select(item => (double)viewport.StrokeLength(item, style.EmSize) * dashScale).ToArray();
            if (intervals.Any(value => !double.IsFinite(value) || value < 0)) return false;
            if (intervals.Length == 0) return true;
            if (intervals.Length % 2 != 0) intervals = [.. intervals, .. intervals];
            dash = new StrokeDash(intervals, viewport.StrokeLength(style.DashOffset, style.EmSize) * dashScale).Normalized();
            if (dash == null) return false;
        }
        var miter = Length(style.Miter, style.EmSize);
        if (!float.IsFinite(miter) || miter < 1) return false;
        var shape = new ShapeStyle(ShapeKind.Path, fill ?? 0, 0)
        {
            Path = geometry, Dash = dash, FillOpenContours = fill != null && geometry.Closed && !geometry.IsFullyClosed,
            FillEnabled = fill != null, Stroke = stroke, StrokeEnabled = strokeWidth > 0,
            StrokeWidth = layerStrokeWidth, RoundCaps = style.StrokeCap == "round",
            StrokeOptions = strokeWidth > 0 && (style.StrokeJoin != "miter" || style.StrokeCap == "square" || miter != 4)
                ? new VectorStroke
                {
                    MiterAngle = 360 / Math.PI * Math.Asin(1 / miter),
                    Cap = style.StrokeCap switch { "square" => StrokeCap.Square, "round" => StrokeCap.Round, _ => StrokeCap.Butt },
                    Join = style.StrokeJoin switch { "round" => StrokeJoin.Round, "bevel" => StrokeJoin.Bevel, _ => StrokeJoin.Miter }
                } : null,
            FillGradient = fillGradient?.Invoke(rect), StrokeGradient = strokeGradient?.Invoke(rect)
        };
        var layer = Layer.Artwork(name, new((int)w, (int)h), shape: shape);
        layer.Opacity = opacity;
        layer.Visible = visible;
        layer.Blend = blend;
        layer.Effects = effects;
        var placement = SKMatrix.CreateScale(1 / zoom, 1 / zoom)
            .PostConcat(SKMatrix.CreateTranslation(rect.Left, rect.Top)).PostConcat(matrix);
        layer.Transform = LayerTransform.FromVectorMatrix(placement, (int)w, (int)h);
        layers.Add(layer);
        return true;
    }

    private enum FilterPlan { None, Native, Raster }

    private static FilterPlan PlanFilter(XElement element, Style style, SKMatrix matrix, ImportState state, out LayerEffects? effects)
    {
        effects = null;
        var filter = Attr(element, "filter", "").Trim();
        if (filter.Length == 0 || filter.Equals("none", StringComparison.OrdinalIgnoreCase)) return FilterPlan.None;
        if (!TryLocalReference(filter, out var id) || !state.Definitions.TryGetValue(id, out var definition) ||
            definition.Name != SvgNamespace + "filter") return FilterPlan.None; // an unresolved filter reference is ignored by SVG
        var primitives = definition.Elements().ToArray();
        var shadow = primitives.Length == 1 && primitives[0].Name == SvgNamespace + "feDropShadow"
            ? primitives[0] : DesignShadow(primitives);
        if (shadow == null) return FilterPlan.Raster;
        var zoom = Math.Max(MathF.Sqrt(matrix.ScaleX * matrix.ScaleX + matrix.SkewY * matrix.SkewY),
            MathF.Sqrt(matrix.ScaleY * matrix.ScaleY + matrix.SkewX * matrix.SkewX));
        if (!float.IsFinite(zoom) || zoom <= 0) zoom = 1;
        float N(string name) => shadow.Attribute(name) is { } raw && Values(raw.Value) is { Length: > 0 } values && float.IsFinite(values[0]) ? values[0] : 0;
        var dx = N("dx") * zoom;
        var dy = N("dy") * zoom;
        var deviation = Values((string?)shadow.Attribute("stdDeviation") ?? "0");
        var sigma = deviation.Length switch { 0 => 0, 1 => deviation[0], _ => Math.Max(deviation[0], deviation[1]) };
        if (!float.IsFinite(dx) || !float.IsFinite(dy) || !float.IsFinite(sigma) || sigma < 0) return FilterPlan.Raster;
        if (!Color(Attr(shadow, "flood-color", "black"), "1", out var flood, style.Color) || flood is not { } rgba) return FilterPlan.Raster;
        var floodOpacity = shadow.Attribute("flood-opacity") is { } fo && float.TryParse(fo.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? Math.Clamp(parsed, 0, 1) : 1;
        var distance = MathF.Sqrt(dx * dx + dy * dy);
        var angle = distance > 0.0001f ? Math.Atan2(dy, -dx) * 180 / Math.PI : 90;
        effects = new LayerEffects
        {
            Shadow = new ShadowEffect
            {
                Enabled = true, Angle = angle, Distance = distance, Blur = Math.Min(ShadowEffect.MaxBlur, sigma * 2 * zoom),
                Color = (rgba & 0xFFFFFF) | 0xFF000000, Opacity = Math.Clamp((rgba >> 24) / 255.0 * floodOpacity, 0, 1)
            }
        };
        return FilterPlan.Native;
    }

    // Figma's single drop shadow: harden SourceAlpha, offset and blur it, subtract
    // the interior, tint the alpha and composite the source graphic over the result.
    private static XElement? DesignShadow(XElement[] steps)
    {
        if (steps is not [var flood, var hard, var offset, var blur, var cut, var tint, var over, var source] ||
            !steps.Select(e => e.Name.LocalName).SequenceEqual(["feFlood", "feColorMatrix", "feOffset", "feGaussianBlur",
                "feComposite", "feColorMatrix", "feBlend", "feBlend"]) ||
            Fraction(Attr(flood, "flood-opacity", "1")) != 0 || Attr(hard, "in", "") != "SourceAlpha" ||
            Attr(cut, "operator", "") != "out" || Attr(cut, "in2", "") != Attr(hard, "result", "hardAlpha") ||
            Attr(over, "mode", "normal") != "normal" || Attr(source, "mode", "normal") != "normal" ||
            Attr(source, "in", "") != "SourceGraphic") return null;
        var values = Values((string?)tint.Attribute("values"));
        if (values.Length != 20 || values.Any(v => !float.IsFinite(v)) ||
            values.Where((_, i) => i is not (4 or 9 or 14 or 18)).Any(v => v != 0)) return null;
        int Channel(int index) => (int)Math.Round(Math.Clamp(values[index], 0, 1) * 255);
        return new XElement(SvgNamespace + "feDropShadow",
            new XAttribute("dx", Attr(offset, "dx", "0")), new XAttribute("dy", Attr(offset, "dy", "0")),
            new XAttribute("stdDeviation", Attr(blur, "stdDeviation", "0")),
            new XAttribute("flood-color", $"#{Channel(4):x2}{Channel(9):x2}{Channel(14):x2}"),
            new XAttribute("flood-opacity", values[18]));
    }

    private static bool ReadEmbeddedImage(XElement element, Style style, SKMatrix matrix, float opacity, string name, bool visible,
        BlendMode blend, LayerEffects? effects, ImportState state, Viewport viewport, int level, List<Layer> layers)
    {
        var reference = (string?)element.Attribute("href") ??
            (string?)element.Attribute(XName.Get("href", "http://www.w3.org/1999/xlink"));
        if (reference == null || reference.Length > MaxSvgCharacters) return true;
        byte[] bytes;
        if (reference.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var split = reference.IndexOf(',');
            if (split > 0 && reference.StartsWith("data:image/svg+xml", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    bytes = reference[..split].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
                        ? Convert.FromBase64String(reference[(split + 1)..])
                        : System.Text.Encoding.UTF8.GetBytes(Uri.UnescapeDataString(reference[(split + 1)..]));
                }
                catch (FormatException) { return false; }
                return EmbeddedSvg(bytes, element, matrix, opacity, name, visible, blend, effects, state, viewport, level, layers);
            }
            if (split < 0 || !reference[..split].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return false;
            try { bytes = Convert.FromBase64String(reference[(split + 1)..]); }
            catch (FormatException) { return false; }
        }
        else if (reference.StartsWith('#')) return true;
        else
        {
            var basePath = EffectiveBasePath(element, state.BasePath);
            if (basePath == null || reference.Contains("://", StringComparison.Ordinal) || reference.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                return false;
            var relative = Uri.UnescapeDataString(reference.Split('#', '?')[0]).Replace('/', Path.DirectorySeparatorChar);
            string full;
            try { full = Path.GetFullPath(Path.Combine(basePath, relative)); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
            var root = Path.GetFullPath(basePath);
            if (!full.StartsWith(root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return false;
            if (!File.Exists(full)) return true;
            try
            {
                var fileInfo = new FileInfo(full);
                if (fileInfo.Length > 64L * 1024 * 1024) return false;
                bytes = File.ReadAllBytes(full);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        }
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec == null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp or SKEncodedImageFormat.Gif))
            return false;
        var info = codec.Info;
        if (!DocumentLimits.FitsSurface(info.Width, info.Height) || (long)info.Width * info.Height > state.Budget)
            throw new InvalidDataException("The SVG exceeds the document memory limit.");
        var width = element.Attribute("width") == null ? info.Width : ResolveLength(element, "width", info.Width, true, viewport, style.EmSize);
        var height = element.Attribute("height") == null ? info.Height : ResolveLength(element, "height", info.Height, false, viewport, style.EmSize);
        var x = ResolveLength(element, "x", 0, true, viewport, style.EmSize);
        var y = ResolveLength(element, "y", 0, false, viewport, style.EmSize);
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0)
            return false;
        if (!TryPreserveAspectRatio((string?)element.Attribute("preserveAspectRatio"), out var none, out var alignX, out var alignY, out var slice) || slice)
            return false;
        float sx = width / info.Width, sy = height / info.Height;
        if (none) { }
        else
        {
            sx = sy = Math.Min(sx, sy);
            x += (width - info.Width * sx) * alignX;
            y += (height - info.Height * sy) * alignY;
        }
        using var stream = new MemoryStream(bytes, writable: false);
        var pixels = ImageFiles.Load(stream, name, ColorDepth.Eight);
        state.Owned.Add(pixels);
        state.Budget -= (long)pixels.Width * pixels.Height;
        var layer = Layer.Raster(name, pixels);
        layer.Opacity = opacity;
        layer.Visible = visible;
        layer.Blend = blend;
        layer.Effects = effects;
        layer.Transform = LayerTransform.FromMatrix(SKMatrix.Concat(matrix, new SKMatrix(sx, 0, x, 0, sy, y, 0, 0, 1)), info.Width, info.Height);
        layers.Add(layer);
        return true;
    }

    // An SVG data URL is a separate document. Keep its CSS, ids and resource scope private,
    // but charge nested artwork against the same limits as its parent.
    private static bool EmbeddedSvg(byte[] bytes, XElement image, SKMatrix matrix, float opacity, string name,
        bool visible, BlendMode blend, LayerEffects? effects, ImportState state, Viewport viewport, int level, List<Layer> layers)
    {
        if (level >= ProjectFile.MaxLayerDepth || (state.EmbeddedBytes -= bytes.Length) < 0) return false;
        using var stream = new MemoryStream(bytes, writable: false);
        var source = SvgSource.Read(stream);
        if (ParseArtwork(source, null) is not { } nested) return false;
        foreach (var key in new[] { "x", "y", "width", "height", "preserveAspectRatio" })
            if (image.Attribute(key) is { } value) nested.SetAttributeValue(key, value.Value);
        var definitions = nested.Descendants().Where(e => e.Attribute("id") != null)
            .DistinctBy(e => (string)e.Attribute("id")!).ToDictionary(e => (string)e.Attribute("id")!);
        var child = new ImportState
        {
            Root = nested, Artwork = source, Definitions = definitions, BasePath = null, Rasterizer = null,
            EditableOnly = state.EditableOnly, Budget = state.Budget, Count = state.Count, Nodes = state.Nodes,
            EmbeddedBytes = state.EmbeddedBytes, Owned = state.Owned
        };
        var group = Layer.Group(name);
        var ok = ReadElement(nested, group.Children, new Style(), matrix, level + 1, viewport, child);
        state.Budget = child.Budget;
        state.Count = child.Count;
        state.Nodes = child.Nodes;
        state.EmbeddedBytes = child.EmbeddedBytes;
        state.Approximate |= child.Approximate;
        if (!ok || group.Children.Count == 0) return false;
        group.Opacity = opacity;
        group.Blend = blend;
        group.Visible = visible;
        group.Effects = effects;
        layers.Add(group);
        return true;
    }

    // SVG lengths and percentages in clipPath content resolve against the closest viewport too.
    private static SKPath? Shape(XElement element, Viewport viewport, float emSize = 16)
    {
        var kind = element.Name.LocalName;
        if (kind == "path")
        {
            try { return SKPath.ParseSvgPathData((string?)element.Attribute("d") ?? ""); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return null; }
        }
        float N(string property, float fallback = 0) => ResolveLength(element, property, fallback, property is not ("y" or "cy" or "y1" or "y2" or "height" or "ry"), viewport, emSize);
        var path = new SKPath();
        switch (kind)
        {
            case "rect":
                var width = N("width");
                var height = N("height");
                var bounds = SKRect.Create(N("x"), N("y"), width, height);
                if (!float.IsFinite(bounds.Left) || !float.IsFinite(bounds.Top) || !float.IsFinite(bounds.Width) || !float.IsFinite(bounds.Height) || bounds.Width <= 0 || bounds.Height <= 0) break;
                var rx = element.Attribute("rx") is { } rxRaw ? ResolveLength(element, "rx", 0, true, viewport, emSize) : float.NaN;
                var ry = element.Attribute("ry") is { } ryRaw ? ResolveLength(element, "ry", 0, false, viewport, emSize) : float.NaN;
                if (!float.IsFinite(rx) && !float.IsFinite(ry)) rx = ry = 0;
                else if (!float.IsFinite(rx)) rx = ry;
                else if (!float.IsFinite(ry)) ry = rx;
                if (rx < 0 || ry < 0) break;
                path.AddRoundRect(bounds, Math.Min(rx, width / 2), Math.Min(ry, height / 2));
                break;
            case "circle":
                var radius = ResolveRadiusPercent(element, "r", 0, viewport, emSize);
                if (!float.IsFinite(radius) || radius < 0) break;
                path.AddCircle(N("cx"), N("cy"), radius);
                break;
            case "ellipse":
                var rxValue = N("rx");
                var ryValue = N("ry");
                if (!float.IsFinite(rxValue) || !float.IsFinite(ryValue) || rxValue < 0 || ryValue < 0) break;
                path.AddOval(SKRect.Create(N("cx") - rxValue, N("cy") - ryValue, 2 * rxValue, 2 * ryValue));
                break;
            case "line":
                path.MoveTo(N("x1"), N("y1")); path.LineTo(N("x2"), N("y2"));
                break;
            case "polygon":
            case "polyline":
                var points = Values((string?)element.Attribute("points"));
                if (points.Length is >= 4 and <= 65536 && points.Length % 2 == 0 && points.All(float.IsFinite))
                    path.AddPoly(Enumerable.Range(0, points.Length / 2).Select(i => new SKPoint(points[2 * i], points[2 * i + 1])).ToArray(),
                        close: kind == "polygon");
                break;
            default:
                path.Dispose();
                return null;
        }
        return path;
    }

    private static bool ViewBoxMatrix(float width, float height, float[] box, string? aspect, out SKMatrix matrix, out Viewport viewport)
    {
        matrix = SKMatrix.Identity;
        viewport = new Viewport(width, height);
        if (box.Length == 0) return true;
        if (box.Length != 4 || box.Any(n => !float.IsFinite(n)) || box[2] <= 0 || box[3] <= 0) return false;
        if (!TryPreserveAspectRatio(aspect, out var none, out var alignX, out var alignY, out var slice)) return false;
        float sx = width / box[2], sy = height / box[3];
        if (none)
            matrix = new(sx, 0, -box[0] * sx, 0, sy, -box[1] * sy, 0, 0, 1);
        else
        {
            var factor = slice ? Math.Max(sx, sy) : Math.Min(sx, sy);
            matrix = new(factor, 0, (width - box[2] * factor) * alignX - box[0] * factor,
                0, factor, (height - box[3] * factor) * alignY - box[1] * factor, 0, 0, 1);
        }
        var vw = matrix.ScaleX != 0 ? width / matrix.ScaleX : box[2];
        var vh = matrix.ScaleY != 0 ? height / matrix.ScaleY : box[3];
        viewport = new Viewport(vw, vh);
        return true;
    }

    private static bool TryPreserveAspectRatio(string? raw, out bool none, out float alignX, out float alignY, out bool slice)
    {
        none = false; alignX = .5f; alignY = .5f; slice = false;
        var tokens = (raw ?? "xMidYMid meet").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var index = 0;
        if (tokens.Length > 0 && tokens[0].Equals("defer", StringComparison.OrdinalIgnoreCase)) index = 1;
        if (index >= tokens.Length) return false;
        var align = tokens[index++];
        if (align.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            if (index != tokens.Length) return false;
            none = true;
            return true;
        }
        var match = Regex.Match(align, @"^x(Min|Mid|Max)Y(Min|Mid|Max)$", RegexOptions.IgnoreCase);
        if (!match.Success) return false;
        static float Align(string value) => value.ToLowerInvariant() switch { "min" => 0, "max" => 1, _ => .5f };
        alignX = Align(match.Groups[1].Value); alignY = Align(match.Groups[2].Value);
        if (index < tokens.Length)
        {
            var mode = tokens[index++];
            if (mode.Equals("slice", StringComparison.OrdinalIgnoreCase)) slice = true;
            else if (!mode.Equals("meet", StringComparison.OrdinalIgnoreCase)) return false;
        }
        return index == tokens.Length;
    }

    private static SKRect? LocalClipBounds(XElement element, Style style, Viewport viewport, ImportState state)
    {
        var kind = element.Name.LocalName;
        if (kind is "path" or "rect" or "circle" or "ellipse" or "line" or "polygon" or "polyline")
        {
            using var path = Shape(element, viewport, style.EmSize);
            return path == null || path.IsEmpty ? null : path.TightBounds;
        }
        if (kind is "text" or "tspan")
        {
            var bounds = SKRect.Empty;
            var x = ResolveLength(element, "x", 0, true, viewport, style.EmSize);
            var y = ResolveLength(element, "y", 0, false, viewport, style.EmSize);
            var value = Regex.Replace(element.Value, @"\s+", " ").Trim();
            AddTextEstimate(SKMatrix.Identity, x, y, style.EmSize, value, ref bounds);
            return bounds.IsEmpty ? null : bounds;
        }
        var result = SKRect.Empty;
        foreach (var child in element.Elements())
            CollectGeometryBounds(child, style, SKMatrix.Identity, viewport, state, ref result, 0);
        return result.IsEmpty ? null : result;
    }

    private static bool NeedsCompositeMask(List<Layer> layers) =>
        Document.Flatten(layers).Any(l => l.HasSvgAppearance || l.Adjustment != null || l.Effects != null);

    private static bool ApplyClip(XElement definition, SKMatrix targetMatrix, SKRect? boundingBox, Style targetStyle,
        Viewport viewport, ImportState state, List<Layer> content)
    {
        var units = Attr(definition, "clipPathUnits", "userSpaceOnUse").Trim();
        var unitsMatrix = SKMatrix.Identity;
        if (units.Equals("objectBoundingBox", StringComparison.OrdinalIgnoreCase))
        {
            if (boundingBox is not { } box || box.Width <= 0 || box.Height <= 0) return false;
            unitsMatrix = new SKMatrix(box.Width, 0, box.Left, 0, box.Height, box.Top, 0, 0, 1);
        }
        else if (!units.Equals("userSpaceOnUse", StringComparison.OrdinalIgnoreCase)) return false;
        if (!TryTransform((string?)definition.Attribute("transform"), out var clipTransform)) return false;
        var localClip = content is [{ IsVector: true } single] && single.Matrix == targetMatrix && !NeedsCompositeMask(content);
        var baseMatrix = SKMatrix.Concat(localClip ? SKMatrix.Identity : targetMatrix, SKMatrix.Concat(unitsMatrix, clipTransform));
        if (boundingBox != null && units == "objectBoundingBox") viewport = new(1, 1);
        using var outline = new SKPath();
        var hasPath = false;
        bool Add(XElement child, SKMatrix parentTransform, int depth)
        {
            if (depth > 16 || child.Name.Namespace != SvgNamespace) return depth <= 16;
            var kind = child.Name.LocalName;
            if (kind is "title" or "desc") return true;
            if (!TryTransform((string?)child.Attribute("transform"), out var childLocal)) return false;
            var matrix = SKMatrix.Concat(parentTransform, childLocal);
            if (kind is "g" or "a" or "switch")
            {
                foreach (var nested in child.Elements())
                    if (!Add(nested, matrix, depth + 1)) return false;
                return true;
            }
            using var path = Shape(child, viewport, targetStyle.EmSize);
            if (path == null || path.IsEmpty) return path != null;
            path.Transform(matrix);
            if ((child.Attribute("clip-rule")?.Value ?? targetStyle.ClipRule).Trim().Equals("evenodd", StringComparison.OrdinalIgnoreCase))
                path.FillType = SKPathFillType.EvenOdd;
            if (!hasPath) { outline.AddPath(path); outline.FillType = path.FillType; hasPath = true; }
            else if (!outline.Op(path, SKPathOp.Union, outline)) return false;
            return true;
        }
        foreach (var child in definition.Elements())
            if (!Add(child, baseMatrix, 0)) return false;
        if (!hasPath || outline.IsEmpty) return false;
        if (!NeedsCompositeMask(content)) return ApplyOutlineMask(outline, content, state, localClip);

        // A filter may move pixels from outside the clip into it. Clipping its input
        // would lose that information. Keep the path on the isolated result instead.
        Layer group;
        if (content is [{ IsGroup: true, SvgClip: null } existing]) group = existing;
        else
        {
            if (++state.Count > EditorSession.MaxLayers) return false;
            group = Layer.Group(content[0].Name);
            group.Visible = content.Any(IsVisibleLayer);
            if (content.Count == 1)
            {
                group.Blend = content[0].Blend;
                content[0].Blend = BlendMode.Normal;
            }
            group.Children.AddRange(content);
            content.Clear();
            content.Add(group);
        }
        if (group.Blend == BlendMode.PassThrough) group.Blend = BlendMode.Normal;
        var origin = SvgFilter.Origin(group);
        outline.Offset(-origin.X, -origin.Y);
        var path = VectorPath.FromOutline(outline, SKRectI.Create(1, 1), true, outline.FillType == SKPathFillType.EvenOdd);
        if (path == null || path.Nodes.Length > DocumentLimits.MaxVectorNodesPerPath) return false;
        if ((state.Nodes += path.Nodes.Length) > DocumentLimits.MaxVectorNodesPerDocument)
            throw new InvalidDataException("The SVG exceeds the document memory limit.");
        group.SvgClip = path;
        return true;
    }

    private static bool ApplyOutlineMask(SKPath outline, IEnumerable<Layer> content, ImportState state, bool alreadyLocal = false)
    {
        foreach (var layer in Document.Flatten(content))
        {
            if (!layer.HasPixels) continue;
            var pixels = layer.SourceSize;
            if (!layer.Matrix.TryInvert(out var inverse)) return false;
            using var local = new SKPath(outline);
            if (!alreadyLocal) local.Transform(inverse);
            if (layer.VectorMask is { } existing)
            {
                using var other = existing.Build(pixels.Width, pixels.Height);
                if (!local.Op(other, SKPathOp.Intersect, local)) return false;
            }
            var mask = VectorPath.FromOutline(local, SKRectI.Create(pixels.Width, pixels.Height), true, local.FillType == SKPathFillType.EvenOdd);
            if (mask == null || mask.Nodes.Length > DocumentLimits.MaxVectorNodesPerPath) return false;
            if ((long)state.Nodes + mask.Nodes.Length > DocumentLimits.MaxVectorNodesPerDocument)
                throw new InvalidDataException("The SVG exceeds the document memory limit.");
            state.Nodes += mask.Nodes.Length;
            layer.VectorMask = mask;
        }
        return true;
    }

    private static string? EffectiveBasePath(XElement element, string? documentBase)
    {
        if (documentBase == null) return null;
        var current = documentBase;
        foreach (var node in element.AncestorsAndSelf().Reverse())
        {
            if (node.Attribute(XmlNamespace + "base") is not { } attribute) continue;
            var reference = attribute.Value.Trim();
            if (reference.Length == 0) continue;
            if (reference.Contains("://", StringComparison.Ordinal)) current = null;
            else if (Path.IsPathRooted(reference)) current = reference;
            else if (current != null)
            {
                try { current = Path.GetFullPath(Path.Combine(current, reference.Replace('/', Path.DirectorySeparatorChar))); }
                catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { current = null; }
            }
        }
        return current;
    }
}
