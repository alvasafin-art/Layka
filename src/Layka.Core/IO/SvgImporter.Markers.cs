using System.Xml.Linq;
using Layka.Editing;
using Layka.Model;
using SkiaSharp;

namespace Layka.IO;

public static partial class SvgImporter
{
    // Materialize markers as ordinary editable paths. Tangents come from the original
    // segments, before conversion to cubic handles adds extra contour endpoints.
    private static bool AddMarkers(SKPath path, Style style, SKMatrix matrix, int level, Viewport viewport,
        ImportState state, List<Layer> layers)
    {
        if (level >= ProjectFile.MaxLayerDepth || ++state.Count > EditorSession.MaxLayers) return false;
        using var iterator = path.CreateRawIterator();
        var points = new SKPoint[4];
        var start = SKPoint.Empty;
        var end = SKPoint.Empty;
        var incoming = SKPoint.Empty;
        var first = true;
        while (true)
        {
            var verb = iterator.Next(points);
            if (verb is SKPathVerb.Move or SKPathVerb.Done)
            {
                if (!first && !Place(style.MarkerEnd, end, incoming, false)) return false;
                if (verb == SKPathVerb.Done) return true;
                start = end = points[0];
                first = true;
                continue;
            }
            var last = verb switch { SKPathVerb.Cubic => 3, SKPathVerb.Quad or SKPathVerb.Conic => 2, _ => 1 };
            if (verb == SKPathVerb.Close) { points[0] = end; points[1] = start; }
            var a = 1;
            var b = last - 1;
            while (a <= last && points[a] == points[0]) a++;
            if (a > last) continue;
            while (b > 0 && points[b] == points[last]) b--;
            var outgoing = points[a] - points[0];
            if (first)
            {
                if (!Place(style.MarkerStart, points[0], outgoing, true)) return false;
                first = false;
            }
            else
            {
                var direction = new SKPoint(incoming.X / incoming.Length + outgoing.X / outgoing.Length,
                    incoming.Y / incoming.Length + outgoing.Y / outgoing.Length);
                if (direction.Length < .0001f) direction = new SKPoint(-incoming.Y, incoming.X);
                if (!Place(style.MarkerMid, points[0], direction, false)) return false;
            }
            end = points[last];
            incoming = end - points[b];
        }

        bool Place(string value, SKPoint anchor, SKPoint tangent, bool reverse)
        {
            if (value == "none") return true;
            if (!TryLocalReference(value.Trim(), out var id) || !state.Definitions.TryGetValue(id, out var marker) ||
                marker.Name != SvgNamespace + "marker") return true;
            var w = Length(marker, "markerWidth", 3);
            var h = Length(marker, "markerHeight", 3);
            var scale = Attr(marker, "markerUnits", "strokeWidth") == "userSpaceOnUse" ? 1 :
                viewport.StrokeLength(style.StrokeWidth, style.EmSize);
            if (!(w > 0 && h > 0 && scale > 0) || !float.IsFinite(w + h + scale) ||
                !ViewBoxMatrix(w, h, Values((string?)marker.Attribute("viewBox")),
                    (string?)marker.Attribute("preserveAspectRatio"), out var view, out var units)) return false;
            var orient = Attr(marker, "orient", "0").Trim();
            var angle = orient is "auto" or "auto-start-reverse"
                ? MathF.Atan2(tangent.Y, tangent.X) + (reverse && orient == "auto-start-reverse" ? MathF.PI : 0)
                : AngleDegrees(orient) * MathF.PI / 180;
            var reference = view.MapPoint(new SKPoint(ResolveLength(marker, "refX", 0, true, units), ResolveLength(marker, "refY", 0, false, units)));
            if (!float.IsFinite(angle + reference.X + reference.Y)) return false;
            var frame = SKMatrix.CreateTranslation(-reference.X, -reference.Y)
                .PostConcat(SKMatrix.CreateScale(scale, scale)).PostConcat(SKMatrix.CreateRotation(angle))
                .PostConcat(SKMatrix.CreateTranslation(anchor.X, anchor.Y)).PostConcat(matrix);
            var paint = ReadStyle(marker, new Style());
            var parts = new List<Layer>();
            string Context(string color) => color switch
            {
                "context-stroke" => style.Stroke, "context-fill" => style.Fill, _ => color
            };
            foreach (var child in marker.Elements())
            {
                if (child.Name.LocalName is "title" or "desc" || Attr(child, "display", "") == "none") continue;
                if (++state.Count > EditorSession.MaxLayers || !TryTransform((string?)child.Attribute("transform"), out var local)) return false;
                var part = ReadStyle(child, paint);
                var opacity = Fraction(Attr(child, "opacity", "1"));
                using var outline = Shape(child, units, part.EmSize);
                if (outline == null || !float.IsFinite(opacity) || opacity is < 0 or > 1 ||
                    !TryAddShape(outline, part with { Fill = Context(part.Fill), Stroke = Context(part.Stroke) },
                        local.PostConcat(view).PostConcat(frame), opacity, id, ReadVisibility(part), BlendMode.Normal,
                        null, state, units, parts)) return false;
            }
            if (Attr(marker, "overflow", "") != "visible")
            {
                using var clip = new SKPath();
                clip.AddRect(SKRect.Create(w, h));
                clip.Transform(frame);
                if (!ApplyOutlineMask(clip, parts, state)) return false;
            }
            layers.AddRange(parts);
            return true;
        }
    }
}
