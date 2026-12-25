using System.Xml.Linq;
using Layka.Editing;
using Layka.Model;
using SkiaSharp;

namespace Layka.IO;

public static partial class SvgImporter
{
    private static SKMatrix BoxMatrix(SKRect box) => new(box.Width, 0, box.Left, 0, box.Height, box.Top, 0, 0, 1);

    // Fully opaque mask paints can be combined exactly as paths in paint order. In luminance
    // masks black cuts a hole, whereas in alpha masks opaque black has the same coverage as white.
    private static bool ApplyMask(XElement mask, SKMatrix matrix, SKRect? bounds, Viewport viewport,
        ImportState state, List<Layer> layers, int level, bool filtered)
    {
        var alpha = Attr(mask, "mask-type", "luminance") == "alpha";
        var relativeRegion = Attr(mask, "maskUnits", "objectBoundingBox") == "objectBoundingBox";
        var relativeContent = Attr(mask, "maskContentUnits", "userSpaceOnUse") == "objectBoundingBox";
        if ((relativeRegion || relativeContent) && (bounds == null || bounds.Value.IsEmpty)) return false;
        var box = bounds.GetValueOrDefault();
        var region = relativeRegion ? new Viewport(1, 1) : viewport;
        var rect = SKRect.Create(ResolveLength(mask, "x", -.1f * region.Width, true, region),
            ResolveLength(mask, "y", -.1f * region.Height, false, region),
            ResolveLength(mask, "width", 1.2f * region.Width, true, region),
            ResolveLength(mask, "height", 1.2f * region.Height, false, region));
        if (!FiniteRect(rect)) return false;
        using var limit = new SKPath();
        limit.AddRect(rect);
        if (relativeRegion) limit.Transform(BoxMatrix(box));
        var units = relativeContent ? new Viewport(1, 1) : viewport;
        using var outline = new SKPath();
        bool Add(XElement child, Style inherited, SKMatrix parent, int depth)
        {
            if (depth > 32 || child.Name.Namespace != SvgNamespace) return false;
            var kind = child.Name.LocalName;
            if (kind is "title" or "desc" or "metadata" || Attr(child, "display", "") == "none") return true;
            if (!TryTransform((string?)child.Attribute("transform"), out var local) ||
                child.Attributes().Any(a => a.Name.LocalName is "filter" or "mask" or "clip-path" && a.Value != "none")) return false;
            var transform = SKMatrix.Concat(parent, local);
            var style = ReadStyle(child, inherited);
            var opacity = Fraction(Attr(child, "opacity", "1"));
            if (opacity == 0) return true;
            if (opacity != 1) return false;
            if (kind is "g" or "a" or "mask")
                return child.Elements().All(e => Add(e, style, transform, depth + 1));
            if (!ReadVisibility(style)) return true;
            if (style.Stroke != "none" || !Color(style.Fill, style.FillOpacity, out var paint, style.Color)) return false;
            if (paint == null || (paint.Value >> 24) == 0) return true;
            if ((paint.Value >> 24) != 255 || !alpha && paint.Value is not (0xffffffff or 0xff000000)) return false;
            using var path = Shape(child, units, style.EmSize);
            if (path == null) return false;
            if (path.IsEmpty) return true;
            path.FillType = style.FillRule == "evenodd" ? SKPathFillType.EvenOdd : SKPathFillType.Winding;
            path.Transform(transform);
            var op = alpha || paint.Value == 0xffffffff ? SKPathOp.Union : SKPathOp.Difference;
            return outline.Op(path, op, outline);
        }
        var content = relativeContent ? BoxMatrix(box) : SKMatrix.Identity;
        if (filtered || !Add(mask, new Style(), content, 0))
        {
            // Render the mask's own stack once, then apply its coverage to the isolated artwork.
            if (!state.ActiveMasks.Add(mask)) return false;
            try
            {
                if ((state.Count += 2) > EditorSession.MaxLayers ||
                    !TryTransform((string?)mask.Attribute("transform"), out var local)) return false;
                var plane = Layer.Group(Attr(mask, "id", "Mask"));
                plane.Blend = BlendMode.Normal;
                plane.Opacity = Fraction(Attr(mask, "opacity", "1"));
                var transform = SKMatrix.Concat(matrix, SKMatrix.Concat(content, local));
                var inherited = ReadStyle(mask, new Style());
                foreach (var child in mask.Elements())
                    if (!ReadElement(child, plane.Children, inherited, transform, level + 2, units, state)) return false;
                var group = Layer.Group(layers[0].Name);
                group.Blend = layers[0].Blend == BlendMode.PassThrough ? BlendMode.Normal : layers[0].Blend;
                if (layers.Count == 1) layers[0].Blend = BlendMode.Normal;
                group.Visible = layers.Any(IsVisibleLayer);
                group.Children.AddRange(layers);
                group.Children.Add(plane);
                var origin = SvgFilter.Origin(plane);
                var regionBounds = matrix.MapRect(limit.Bounds);
                group.SvgCoverage = new(plane.Id, !alpha, regionBounds.Left - origin.X, regionBounds.Top - origin.Y,
                    regionBounds.Width, regionBounds.Height);
                layers.Clear();
                layers.Add(group);
                return true;
            }
            finally { state.ActiveMasks.Remove(mask); }
        }
        if (!outline.Op(limit, SKPathOp.Intersect, outline)) return false;
        if (outline.IsEmpty)
        {
            foreach (var layer in layers) layer.Visible = false;
            return true;
        }
        outline.Transform(matrix);
        return ApplyOutlineMask(outline, layers, state);
    }

    private static bool FiniteRect(SKRect rect) => rect.Width > 0 && rect.Height > 0 &&
        float.IsFinite(rect.Left) && float.IsFinite(rect.Right) && float.IsFinite(rect.Top) && float.IsFinite(rect.Bottom);

    // Combine the repetitions of each solid motif into a compound path, not thousands of
    // layers. Clip in tile coordinates before repeating, then apply the shape's outline.
    private static bool TryPattern(XElement pattern, SKPath path, Style style, SKMatrix matrix, float opacity,
        string name, bool visible, BlendMode blend, LayerEffects? effects, ImportState state, Viewport viewport, List<Layer> layers)
    {
        var box = path.TightBounds;
        if (!FiniteRect(box) || pattern.Attributes().Any(a => a.Name.LocalName == "href") ||
            Attr(pattern, "overflow", "") == "visible" || !TryTransform((string?)pattern.Attribute("patternTransform"), out var transform) ||
            !transform.TryInvert(out var inverse)) return false;
        var relative = Attr(pattern, "patternUnits", "objectBoundingBox") == "objectBoundingBox";
        var units = relative ? new Viewport(1, 1) : viewport;
        var x = ResolveLength(pattern, "x", 0, true, units);
        var y = ResolveLength(pattern, "y", 0, false, units);
        var w = ResolveLength(pattern, "width", 0, true, units);
        var h = ResolveLength(pattern, "height", 0, false, units);
        if (relative)
        {
            x = box.Left + x * box.Width;
            y = box.Top + y * box.Height;
            w *= box.Width;
            h *= box.Height;
        }
        if (!FiniteRect(SKRect.Create(x, y, w, h))) return false;
        var content = SKMatrix.Identity;
        var contentViewport = viewport;
        if (pattern.Attribute("viewBox") is { } viewBox)
        {
            if (!ViewBoxMatrix(w, h, Values(viewBox.Value), (string?)pattern.Attribute("preserveAspectRatio"),
                out content, out contentViewport)) return false;
        }
        else if (Attr(pattern, "patternContentUnits", "") == "objectBoundingBox")
        {
            content = SKMatrix.CreateScale(box.Width, box.Height);
            contentViewport = new(1, 1);
        }
        var area = inverse.MapRect(box);
        var firstX = x + MathF.Floor((area.Left - x) / w) * w;
        var firstY = y + MathF.Floor((area.Top - y) / h) * h;
        var columns = Math.Ceiling((area.Right - firstX) / w);
        var rows = Math.Ceiling((area.Bottom - firstY) / h);
        if (!(columns > 0 && rows > 0 && columns * rows <= DocumentLimits.MaxVectorNodesPerPath)) return false;
        var fillOpacity = Fraction(style.FillOpacity);
        if (!float.IsFinite(fillOpacity) || fillOpacity is < 0 or > 1) return false;
        using var tile = new SKPath();
        tile.AddRect(SKRect.Create(w, h));
        var group = Layer.Group(name);
        group.Opacity = opacity;
        group.Blend = blend;
        group.Visible = visible;
        group.Effects = effects;
        var fill = Layer.Group("Pattern");
        fill.Opacity = fillOpacity;
        fill.Blend = BlendMode.Normal;
        var inherited = ReadStyle(pattern, new Style());
        foreach (var child in pattern.Elements())
        {
            if (child.Name.LocalName is "title" or "desc" || Attr(child, "display", "") == "none") continue;
            var motif = ReadStyle(child, inherited);
            if (!ReadVisibility(motif)) continue;
            var strength = Fraction(Attr(child, "opacity", "1"));
            if (!float.IsFinite(strength) || strength is < 0 or > 1 || motif.Stroke != "none" ||
                !Color(motif.Fill, motif.FillOpacity, out _, motif.Color) ||
                child.Attributes().Any(a => a.Name.LocalName is "clip-path" or "mask" or "filter") ||
                !TryTransform((string?)child.Attribute("transform"), out var local)) return false;
            using var part = Shape(child, contentViewport, motif.EmSize);
            if (part == null) return false;
            part.FillType = motif.FillRule == "evenodd" ? SKPathFillType.EvenOdd : SKPathFillType.Winding;
            part.Transform(SKMatrix.Concat(content, local));
            if (!part.Op(tile, SKPathOp.Intersect, part)) return false;
            if (part.IsEmpty) continue;
            if (part.PointCount * columns * rows > DocumentLimits.MaxVectorNodesPerPath || ++state.Count > EditorSession.MaxLayers) return false;
            using var repeated = new SKPath();
            for (var row = 0; row < rows; row++)
                for (var col = 0; col < columns; col++)
                    repeated.AddPath(part, firstX + col * w, firstY + row * h);
            repeated.Transform(transform);
            if (!TryAddShape(repeated, motif with { FillRule = "evenodd" }, matrix, strength,
                Attr(child, "id", child.Name.LocalName), true, BlendMode.Normal, null, state, viewport, fill.Children)) return false;
        }
        using var clip = new SKPath(path) { FillType = style.FillRule == "evenodd" ? SKPathFillType.EvenOdd : SKPathFillType.Winding };
        clip.Transform(matrix);
        if (fill.Children.Count == 0 || !ApplyOutlineMask(clip, fill.Children, state)) return false;
        group.Children.Add(fill);
        if (style.Stroke != "none" && !TryAddShape(path, style with { Fill = "none" }, matrix, 1, "Stroke", true,
            BlendMode.Normal, null, state, viewport, group.Children)) return false;
        if ((state.Count += 2) > EditorSession.MaxLayers) return false;
        layers.Add(group);
        return true;
    }
}
