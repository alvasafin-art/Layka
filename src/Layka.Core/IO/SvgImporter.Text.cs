using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Layka.Editing;
using Layka.Model;
using Layka.Text;
using SkiaSharp;

namespace Layka.IO;

public static partial class SvgImporter
{
    private static readonly XNamespace XmlNamespace = "http://www.w3.org/XML/1998/namespace";

    private sealed record TextRun(string Text, Style Style, float? X, float? Y, float Dx, float Dy);

    private static bool ReadTextElement(XElement element, List<Layer> layers, Style style, SKMatrix matrix, float opacity,
        string name, bool visible, BlendMode blend, LayerEffects? effects, ImportState state, Viewport viewport)
    {
        var children = element.Elements().ToArray();
        if (children is [var along] && along.Name == SvgNamespace + "textPath" && !along.HasElements &&
            !element.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)))
        {
            var reference = along.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value;
            if (reference is not ['#', ..] || !state.Definitions.TryGetValue(reference[1..], out var guide) ||
                !TryTransform((string?)guide.Attribute("transform"), out var transform)) return false;
            using var path = Shape(guide, viewport, style.EmSize);
            if (path == null) return false;
            path.Transform(transform);
            using var measure = new SKPathMeasure(path, false);
            var run = ReadStyle(along, style);
            var text = Regex.Replace(along.Value, @"\s+", " ").Trim();
            if (text.Length == 0) return true;
            if (text.Length > TextStyle.MaxLength || measure.Length <= 0) return false;
            var offset = ResolveLength(along, "startOffset", 0, true, new Viewport(measure.Length, measure.Length), run.EmSize);
            using var outline = BuildGlyphOutline(run, text, state, out _, measure, offset);
            if (outline == null) return false;
            return outline.IsEmpty || TryAddShape(outline, run, matrix, opacity * Fraction(Attr(along, "opacity", "1")),
                name == "text" ? text : name, visible && ReadVisibility(run), blend, effects, state, viewport, layers);
        }
        if (children.Length == 0)
        {
            if (TryEditableText(element, style, matrix, opacity, name, visible, blend, effects, state, viewport, null, null, null, null, layers))
                return true;
            if (ReadVectorText(element, style, matrix, opacity, name, visible, blend, effects, state, viewport, layers)) return true;
            return false;
        }
        if (children.All(child => child.Name == SvgNamespace + "tspan") &&
            !element.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)))
        {
            // Lines positioned by design tools: x/y tspans become a group of editable text layers.
            if (children.All(child => !child.HasElements && (child.Attribute("x") != null && child.Attribute("y") != null ||
                child == children[0] && child.Attribute("x") == null && child.Attribute("y") == null)))
            {
                var lines = new List<Layer>();
                var editable = true;
                foreach (var span in children)
                {
                    var spanStyle = ReadStyle(span, style);
                    if (spanStyle.Fill.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) spanStyle = spanStyle with { Fill = spanStyle.Color };
                    if (spanStyle.Stroke.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) spanStyle = spanStyle with { Stroke = spanStyle.Color };
                    var spanOpacity = Fraction(Attr(span, "opacity", "1"));
                    if (!float.IsFinite(spanOpacity) || spanOpacity is < 0 or > 1) { editable = false; break; }
                    var parentX = (string?)element.Attribute("x");
                    var parentY = (string?)element.Attribute("y");
                    if (!TryEditableText(span, spanStyle, matrix, spanOpacity, (string?)span.Attribute("data-name") ?? name,
                            ReadVisibility(spanStyle), ReadBlend(span, false), null, state, viewport, parentX, parentY, null, null, lines))
                    {
                        editable = false;
                        break;
                    }
                }
                if (editable && lines.Count > 0)
                {
                    var group = Layer.Group(name);
                    group.Opacity = opacity;
                    group.Blend = blend;
                    group.Effects = effects;
                    group.Children.AddRange(lines);
                    group.Visible = lines.Any(IsVisibleLayer);
                    layers.Add(group);
                    return true;
                }
            }
        }
        // Sequential inline tspans without explicit positions. A uniform style stays one editable
        // text layer; mixed sizes, faces, paints or offsets are outlined as vector glyphs below.
        if (TryEditableFlow(element, style, out var flow, out var preserve))
        {
            if (TryEditableText(element, style, matrix, opacity, name, visible, blend, effects, state, viewport, null, null, flow, preserve, layers))
                return true;
        }
        if (ReadVectorText(element, style, matrix, opacity, name, visible, blend, effects, state, viewport, layers)) return true;
        return false;
    }

    private static bool ReadVisibility(Style style) => style.Visibility.Trim().ToLowerInvariant() is not ("hidden" or "collapse");

    private static bool TryEditableFlow(XElement element, Style style, out string value, out bool preserve)
    {
        value = "";
        var keepSpace = element.AncestorsAndSelf().Attributes(XmlNamespace + "space").Any(a => a.Value == "preserve");
        preserve = keepSpace;
        var builder = new System.Text.StringBuilder();
        var ok = true;
        void Collect(XElement container, Style expected)
        {
            foreach (var node in container.Nodes())
            {
                if (node is XText text)
                {
                    if (!keepSpace && string.IsNullOrWhiteSpace(text.Value) && text.Value.Contains('\n')) { if (container != element) continue; }
                    builder.Append(text.Value);
                }
                else if (node is XElement child)
                {
                    if (child.Name != SvgNamespace + "tspan" || child.HasElements ||
                        child.Attribute("x") != null || child.Attribute("y") != null ||
                        child.Attribute("dx") != null || child.Attribute("dy") != null ||
                        child.Attribute("rotate") != null || child.Attribute("textLength") != null ||
                        child.Attribute("textPath") != null || ReadStyle(child, expected) != expected)
                    {
                        ok = false;
                        return;
                    }
                    Collect(child, expected);
                    if (!ok) return;
                }
            }
        }
        Collect(element, style);
        if (!ok) return false;
        value = keepSpace ? Regex.Replace(builder.ToString(), @"[\r\n\t]", " ") : Regex.Replace(builder.ToString(), @"\s+", " ").Trim();
        return value.Length > 0;
    }

    private static readonly Lazy<HashSet<string>> InstalledFamilies = new(() =>
        new HashSet<string>(SKFontManager.Default.FontFamilies, StringComparer.OrdinalIgnoreCase));

    private static string ResolveSvgFamily(Style style, ImportState state)
    {
        // Respect the SVG list in order, including document-private embedded faces. A generic
        // family must resolve to an installed face before measuring text or placing glyphs.
        string? first = null;
        foreach (var raw in style.FontFamily.Split(',', 32))
        {
            var family = raw.Trim().Trim('\'', '"');
            if (family.Length == 0) continue;
            first ??= family;
            if (state.Artwork.FontDefinitions(family).Any() || InstalledFamilies.Value.Contains(family)) return family;
            string[] aliases = family.ToLowerInvariant() switch
            {
                "sans-serif" => ["Arial", "Liberation Sans", "DejaVu Sans"],
                "serif" => ["Times New Roman", "Liberation Serif", "DejaVu Serif"],
                "monospace" => ["Courier New", "Liberation Mono", "DejaVu Sans Mono"],
                "system-ui" => ["Segoe UI", "Helvetica Neue", "DejaVu Sans"],
                _ => []
            };
            foreach (var alias in aliases)
                if (InstalledFamilies.Value.Contains(alias)) return alias;
        }
        return first ?? TextStyle.DefaultFontFamily;
    }

    private static bool TryEditableText(XElement element, Style style, SKMatrix matrix, float opacity, string name,
        bool visible, BlendMode blend, LayerEffects? effects, ImportState state, Viewport viewport,
        string? defaultX, string? defaultY, string? overrideValue, bool? overridePreserve, List<Layer> layers)
    {
        if (element.HasElements && overrideValue == null) return false;
        if (style.Stroke.Trim() is { Length: > 0 } strokeText && !strokeText.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            // A visible text stroke is outlined below; a fully transparent or zero-width stroke is ignored.
            if (!Color(style.Stroke, style.StrokeOpacity, out var strokeColor, style.Color)) return false;
            var width = Length(style.StrokeWidth, style.EmSize);
            if (strokeColor is { } sc && (sc >> 24) != 0 && float.IsFinite(width) && width > 0) return false;
        }
        if (element.Attributes().Any(a => a.Name.LocalName is "rotate" or "textLength" or "textPath")) return false;
        var preserve = overridePreserve ?? element.AncestorsAndSelf().Attributes(XmlNamespace + "space").Any(a => a.Value == "preserve");
        var raw = overrideValue ?? element.Value;
        var value = preserve ? Regex.Replace(raw, @"[\r\n\t]", " ") : Regex.Replace(raw, @"\s+", " ").Trim();
        if (value.Length == 0) return true;
        var size = style.EmSize;
        var spacing = style.LetterSpacing.Trim();
        var tracking = spacing.Equals("normal", StringComparison.OrdinalIgnoreCase) || spacing.Length == 0 ? 0 : Length(spacing, size);
        if (!float.IsFinite(tracking) || tracking is < -100 or > 1000) return false;
        if (value.Length > TextStyle.MaxLength || !float.IsFinite(size) || size <= 0 || size > 4096) return false;
        // Use a non-degenerate probe box: an objectBoundingBox gradient with an empty box would
        // collapse to its last stop and wrongly look like a solid fill that editable text can keep.
        var paint = Paint(style.Fill, style.FillOpacity, state.Definitions, new SKRect(0, 0, 100, 100), viewport, style.Color, out var fill, out var gradient);
        if (paint != PaintStatus.Ok || gradient != null) return false;
        if (fill == null) return true;
        var (weight, italic) = FontAttributes(style);
        var family = ResolveSvgFamily(style, state);
        var text = new TextStyle
        {
            FontSource = element.AncestorsAndSelf().Select(x => x.Annotation<SvgSource>()).FirstOrDefault(x => x != null),
            FontStyle = new(Math.Clamp(weight, 1, 1000), 5, italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright),
            Text = value, Size = size, Tracking = tracking, Kerning = style.FontKerning != "none", Color = fill.Value,
            FontFamily = family, Bold = weight >= 600, Italic = italic
        }.Clamped();
        var layout = new TextLayout(text);
        if (!DocumentLimits.FitsSurface(layout.Width, layout.Height) || (long)layout.Width * layout.Height > state.Budget)
            throw new InvalidDataException("The SVG exceeds the document memory limit.");
        var line = layout.Lines[0];
        var anchor = style.TextAnchor.Trim().ToLowerInvariant() switch { "middle" => line.VisibleWidth / 2, "end" => line.VisibleWidth, _ => 0 };
        var xRaw = (string?)element.Attribute("x") ?? defaultX;
        var yRaw = (string?)element.Attribute("y") ?? defaultY;
        var xValue = xRaw == null ? 0 : ResolveLength(element, "x", 0, true, viewport, size);
        if (xRaw != null && xRaw != (string?)element.Attribute("x")) xValue = Length(xRaw, size);
        var yValue = yRaw == null ? 0 : ResolveLength(element, "y", 0, false, viewport, size);
        if (yRaw != null && yRaw != (string?)element.Attribute("y")) yValue = Length(yRaw, size);
        var dx = element.Attribute("dx") is { } dxValue ? Length(dxValue.Value, size) : 0;
        var dy = element.Attribute("dy") is { } dyValue ? Length(dyValue.Value, size) : 0;
        var shift = BaselineShift(style, value, state);
        var x = xValue + dx - line.X - anchor;
        var y = yValue + dy + shift - line.Baseline;
        if (!float.IsFinite(x) || !float.IsFinite(y)) return false;
        var layer = Layer.Artwork(name == "text" || name == "tspan" ? text.LayerName() : name,
            new(layout.Width, layout.Height), text: text);
        layer.Opacity = opacity;
        layer.Visible = visible;
        layer.Blend = blend;
        layer.Effects = effects;
        layer.Transform = LayerTransform.FromVectorMatrix(SKMatrix.Concat(matrix, SKMatrix.CreateTranslation(x, y)), layout.Width, layout.Height);
        layers.Add(layer);
        return true;
    }

    private static (int Weight, bool Italic) FontAttributes(Style style)
    {
        var bold = style.FontWeight.Trim().ToLowerInvariant() is "bold" or "bolder";
        var weight = int.TryParse(style.FontWeight, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number
            : bold ? 700 : style.FontWeight.Trim().Equals("lighter", StringComparison.OrdinalIgnoreCase) ? 300 : 400;
        var italic = style.FontStyle.Trim().ToLowerInvariant() is "italic" or "oblique";
        return (Math.Clamp(weight, 1, 1000), italic);
    }

    // Editable TextStyle covers solid, uniformly styled horizontal text. Stroke, gradient fills,
    // mixed inline tspans and positioned runs are drawn as glyph outlines and stay vector shapes.
    private static bool ReadVectorText(XElement element, Style style, SKMatrix matrix, float opacity, string name,
        bool visible, BlendMode blend, LayerEffects? effects, ImportState state, Viewport viewport, List<Layer> layers)
    {
        var runs = new List<TextRun>();
        BuildRuns(element, style, null, null, 0, 0, runs, 0);
        if (runs.Count == 0) return true;
        var measured = new List<(TextRun Run, SKPath Outline, float Advance)>();
        {
            foreach (var run in runs)
            {
                if (run.Text.Length == 0) continue;
                var outline = BuildGlyphOutline(run.Style, run.Text, state, out var advance);
                if (outline == null) return false;
                measured.Add((run, outline, advance));
            }
            if (measured.Count == 0) return true;
            var positions = new float[measured.Count];
            var baselines = new float[measured.Count];
            var explicitStarts = new List<int>();
            float penX = 0, penY = 0;
            for (var i = 0; i < measured.Count; i++)
            {
                var run = measured[i].Run;
                if (run.X != null || run.Y != null)
                {
                    explicitStarts.Add(i);
                    if (run.X is { } rx) penX = rx;
                    if (run.Y is { } ry) penY = ry;
                }
                penX += run.Dx;
                penY += run.Dy;
                var baselineShift = BaselineShift(run.Style, run.Text, state);
                positions[i] = penX;
                baselines[i] = penY + baselineShift;
                penX += measured[i].Advance;
            }
            // text-anchor aligns every chunk started by an absolute x/y against its own visible width.
            var chunkStarts = new List<int> { 0 };
            chunkStarts.AddRange(explicitStarts.Where(i => i > 0));
            chunkStarts = chunkStarts.Distinct().Order().ToList();
            for (var c = 0; c < chunkStarts.Count; c++)
            {
                var start = chunkStarts[c];
                var end = c + 1 < chunkStarts.Count ? chunkStarts[c + 1] : measured.Count;
                var anchor = measured[start].Run.Style.TextAnchor.Trim().ToLowerInvariant();
                if (anchor == "start") continue;
                var width = positions[end - 1] + measured[end - 1].Advance - positions[start];
                var shift = anchor == "middle" ? -width / 2 : anchor == "end" ? -width : 0;
                for (var i = start; i < end; i++) positions[i] += shift;
            }
            var produced = new List<Layer>();
            var total = 0;
            for (var index = 0; index < measured.Count; index++)
            {
                var (run, outline, _) = measured[index];
                using (outline)
                {
                    if (outline.IsEmpty) continue;
                    using var placed = new SKPath(outline);
                    placed.Transform(SKMatrix.CreateTranslation(positions[index], baselines[index]));
                    if (++total > EditorSession.MaxLayers) return false;
                    var runName = name is "text" or "tspan" ? (run.Text.Trim() is { Length: > 0 } label ? label[..Math.Min(32, label.Length)] : "text") : name;
                    if (!TryAddShape(placed, run.Style, matrix, 1, runName, true, BlendMode.Normal, null, state, viewport, produced)) return false;
                }
            }
            if (produced.Count == 0) return true;
            if (produced.Count == 1 && effects == null)
            {
                produced[0].Opacity = opacity;
                produced[0].Visible = visible;
                produced[0].Blend = blend;
                layers.Add(produced[0]);
                return true;
            }
            var group = Layer.Group(name);
            group.Opacity = opacity;
            group.Visible = visible && produced.Any(IsVisibleLayer);
            group.Blend = blend;
            group.Effects = effects;
            group.Children.AddRange(produced);
            layers.Add(group);
            return true;
        }
    }

    private static void BuildRuns(XElement element, Style inherited, float? pendingX, float? pendingY, float pendingDx, float pendingDy,
        List<TextRun> runs, int depth)
    {
        if (depth > 32) return;
        var style = ReadStyle(element, inherited);
        if (style.Fill.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) style = style with { Fill = style.Color };
        if (style.Stroke.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) style = style with { Stroke = style.Color };
        var preserve = element.AncestorsAndSelf().Attributes(XmlNamespace + "space").Any(a => a.Value == "preserve");
        var x = element.Attribute("x") is { } rawX ? Length(rawX.Value, style.EmSize) : pendingX;
        var y = element.Attribute("y") is { } rawY ? Length(rawY.Value, style.EmSize) : pendingY;
        var dx = pendingDx + (element.Attribute("dx") is { } rawDx ? Length(rawDx.Value, style.EmSize) : 0);
        var dy = pendingDy + (element.Attribute("dy") is { } rawDy ? Length(rawDy.Value, style.EmSize) : 0);
        if (!float.IsFinite(x ?? 0) || !float.IsFinite(y ?? 0) || !float.IsFinite(dx) || !float.IsFinite(dy)) return;
        var first = true;
        foreach (var node in element.Nodes())
        {
            if (node is XText text)
            {
                var value = text.Value;
                if (!preserve)
                {
                    if (string.IsNullOrWhiteSpace(value) && value.Contains('\n')) continue;
                    value = Regex.Replace(value, @"\s+", " ");
                }
                else value = Regex.Replace(value, @"[\r\n\t]", " ");
                if (value.Length == 0) continue;
                if (runs.Count == 0 && !preserve) value = value.TrimStart();
                runs.Add(new TextRun(value, style, first ? x : null, first ? y : null, first ? dx : 0, first ? dy : 0));
                first = false;
            }
            else if (node is XElement child && child.Name == SvgNamespace + "tspan")
            {
                BuildRuns(child, style, first ? x : null, first ? y : null, first ? dx : 0, first ? dy : 0, runs, depth + 1);
                first = false;
            }
        }
    }

    private static float BaselineShift(Style style, string value, ImportState state)
    {
        var baseline = style.AlignmentBaseline is "auto" or "baseline" ? style.DominantBaseline : style.AlignmentBaseline;
        var size = style.EmSize;
        var lift = style.Shift switch
        {
            "baseline" or "normal" => 0, "super" => size * .5f, "sub" => -size * .25f,
            _ => style.Shift.EndsWith('%') ? Length(style.Shift[..^1], size) * size / 100 : Length(style.Shift, size)
        };
        if (baseline is "auto" or "alphabetic" or "baseline") return -lift;
        var (weight, italic) = FontAttributes(style);
        var face = new TextFace(ResolveSvgFamily(style, state), weight >= 600, italic)
            { FontStyle = new(weight, 5, italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright) };
        using var font = new SKFont(state.Artwork.Match(face, value, 0) ?? TextLayout.TypefaceFor(face), size)
            { Hinting = SKFontHinting.None };
        var metrics = font.Metrics;
        var xHeight = metrics.XHeight > 0 ? metrics.XHeight : size * .5f;
        return (baseline switch
        {
            "middle" => xHeight * .5f, "central" => -(metrics.Ascent + metrics.Descent) * .5f,
            "hanging" => -metrics.Ascent * .8f,
            "text-top" or "text-before-edge" or "before-edge" => -metrics.Ascent,
            "text-bottom" or "text-after-edge" or "after-edge" or "ideographic" => -metrics.Descent,
            "mathematical" => xHeight * .5f, _ => 0
        }) - lift;
    }

    private static SKPath? BuildGlyphOutline(Style style, string text, ImportState state, out float advance,
        SKPathMeasure? measure = null, float offset = 0)
    {
        advance = 0;
        var size = style.EmSize;
        if (!float.IsFinite(size) || size <= 0 || size > 4096) return null;
        var (weight, italic) = FontAttributes(style);
        var family = ResolveSvgFamily(style, state);
        var face = new TextFace(family, weight >= 600, italic) { FontStyle = new(weight, 5, italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright) };
        var typeface = state.Artwork.Match(face, text, 0) ?? TextLayout.TypefaceFor(face);
        using var font = new SKFont(typeface, (float)size) { Subpixel = true, Edging = SKFontEdging.Antialias, Hinting = SKFontHinting.None };
        if (face.FontStyle == null && face.Bold && typeface.FontWeight < (int)SKFontStyleWeight.SemiBold) font.Embolden = true;
        if (face.FontStyle == null && face.Italic && typeface.FontSlant == SKFontStyleSlant.Upright) font.SkewX = -.25f;
        var spacing = style.LetterSpacing.Trim();
        var tracking = spacing.Equals("normal", StringComparison.OrdinalIgnoreCase) || spacing.Length == 0 ? 0 : Length(spacing, size);
        if (!float.IsFinite(tracking) || tracking is < -100 or > 1000) return null;
        var glyphs = font.GetGlyphs(text);
        if (glyphs.Length == 0) return new SKPath();
        var widths = font.GetGlyphWidths(glyphs, out _);
        if (style.FontKerning != "none")
        {
            using var shaping = new OpenTypeGlyphs(Typography.Default);
            shaping.ApplyKerning(font, text, glyphs, widths);
        }
        var baseline = measure == null ? 0 : BaselineShift(style, text, state);
        var outline = new SKPath();
        float cursor = 0;
        if (measure != null)
        {
            var length = widths.Sum() + tracking * (glyphs.Length - 1);
            cursor = offset - (style.TextAnchor switch { "middle" => length / 2, "end" => length, _ => 0 });
        }
        for (var i = 0; i < glyphs.Length; i++)
        {
            using var glyph = font.GetGlyphPath(glyphs[i]);
            var width = i < widths.Length ? widths[i] : 0;
            var center = cursor + width / 2;
            if (glyph != null && !glyph.IsEmpty)
            {
                if (measure == null) outline.AddPath(glyph, cursor, 0);
                else if (center >= 0 && center <= measure.Length &&
                         measure.GetPositionAndTangent(center, out var point, out var tangent))
                {
                    glyph.Transform(SKMatrix.CreateTranslation(-width / 2, baseline)
                        .PostConcat(SKMatrix.CreateRotation(MathF.Atan2(tangent.Y, tangent.X)))
                        .PostConcat(SKMatrix.CreateTranslation(point.X, point.Y)));
                    outline.AddPath(glyph);
                }
            }
            cursor += width + tracking;
        }
        advance = cursor;
        return outline;
    }
}
