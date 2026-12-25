using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Layka.Model;
using SkiaSharp;

namespace Layka.IO;

public static partial class SvgImporter
{
    private readonly record struct Viewport(float Width, float Height)
    {
        public float Diagonal => MathF.Sqrt((Width * Width + Height * Height) / 2);
        public float StrokeLength(string raw, float em) =>
            raw.TrimEnd().EndsWith('%') ? Fraction(raw) * Diagonal : Length(raw, em);
    }

    private enum PaintStatus { Ok, Unsupported, Invalid }

    // Inheritable presentation properties. Geometry and non-inherited paint attributes are
    // read on the element that owns them.
    private sealed record Style
    {
        public string Fill { get; init; } = "black";
        public string Stroke { get; init; } = "none";
        public string FillOpacity { get; init; } = "1";
        public string StrokeOpacity { get; init; } = "1";
        public string StrokeWidth { get; init; } = "1";
        public string FillRule { get; init; } = "nonzero";
        public string StrokeCap { get; init; } = "butt";
        public string StrokeJoin { get; init; } = "miter";
        public string Color { get; init; } = "black";
        public string FontKerning { get; init; } = "auto";
        public string Shift { get; init; } = "baseline";
        public string LetterSpacing { get; init; } = "normal";
        public string Dash { get; init; } = "none";
        public string DashOffset { get; init; } = "0";
        public string Miter { get; init; } = "4";
        public string FontFamily { get; init; } = TextStyle.DefaultFontFamily;
        public string FontSize { get; init; } = "16";
        public float EmSize { get; init; } = 16;
        public string FontWeight { get; init; } = "normal";
        public string FontStyle { get; init; } = "normal";
        public string TextAnchor { get; init; } = "start";
        public string Visibility { get; init; } = "visible";
        public string DominantBaseline { get; init; } = "auto";
        public string AlignmentBaseline { get; init; } = "auto";
        public string MarkerStart { get; init; } = "none";
        public string MarkerMid { get; init; } = "none";
        public string MarkerEnd { get; init; } = "none";
        public string ClipRule { get; init; } = "nonzero";
        public string VectorEffect { get; init; } = "none";
    }

    private static string Attr(XElement element, string name, string fallback) => (string?)element.Attribute(name) ?? fallback;

    private static Style ReadStyle(XElement element, Style inherited)
    {
        var fontSize = Attr(element, "font-size", inherited.FontSize);
        return inherited with
        {
            Fill = Attr(element, "fill", inherited.Fill),
            Stroke = Attr(element, "stroke", inherited.Stroke),
            FillOpacity = Attr(element, "fill-opacity", inherited.FillOpacity),
            StrokeOpacity = Attr(element, "stroke-opacity", inherited.StrokeOpacity),
            StrokeWidth = Attr(element, "stroke-width", inherited.StrokeWidth),
            FillRule = Attr(element, "fill-rule", inherited.FillRule),
            StrokeCap = Attr(element, "stroke-linecap", inherited.StrokeCap),
            StrokeJoin = Attr(element, "stroke-linejoin", inherited.StrokeJoin),
            Color = Attr(element, "color", inherited.Color),
            FontKerning = Attr(element, "font-kerning", inherited.FontKerning),
            Shift = Attr(element, "baseline-shift", inherited.Shift),
            LetterSpacing = Attr(element, "letter-spacing", inherited.LetterSpacing),
            Dash = Attr(element, "stroke-dasharray", inherited.Dash),
            DashOffset = Attr(element, "stroke-dashoffset", inherited.DashOffset),
            Miter = Attr(element, "stroke-miterlimit", inherited.Miter),
            FontFamily = Attr(element, "font-family", inherited.FontFamily),
            FontSize = fontSize,
            EmSize = element.Attribute("font-size") == null ? inherited.EmSize : ResolveFontSize(fontSize, inherited.EmSize),
            FontWeight = Attr(element, "font-weight", inherited.FontWeight),
            FontStyle = Attr(element, "font-style", inherited.FontStyle),
            TextAnchor = Attr(element, "text-anchor", inherited.TextAnchor),
            Visibility = Attr(element, "visibility", inherited.Visibility),
            DominantBaseline = Attr(element, "dominant-baseline", inherited.DominantBaseline),
            AlignmentBaseline = Attr(element, "alignment-baseline", inherited.AlignmentBaseline),
            MarkerStart = Attr(element, "marker-start", Attr(element, "marker", inherited.MarkerStart)),
            MarkerMid = Attr(element, "marker-mid", Attr(element, "marker", inherited.MarkerMid)),
            MarkerEnd = Attr(element, "marker-end", Attr(element, "marker", inherited.MarkerEnd)),
            ClipRule = Attr(element, "clip-rule", inherited.ClipRule),
            VectorEffect = Attr(element, "vector-effect", "none")
        };
    }

    private static float ResolveFontSize(string raw, float parentSize)
    {
        raw = raw.Trim();
        if (raw.Length == 0 || raw.Equals("inherit", StringComparison.OrdinalIgnoreCase)) return parentSize;
        float size;
        if (raw.EndsWith('%'))
        {
            var number = Length(raw[..^1], parentSize);
            size = float.IsFinite(number) ? parentSize * number / 100 : float.NaN;
        }
        else size = Length(raw, parentSize);
        return float.IsFinite(size) && size > 0 ? Math.Min(size, 4096) : parentSize;
    }

    private static BlendMode ReadBlend(XElement element, bool group)
    {
        var raw = ((string?)element.Attribute("mix-blend-mode") ?? "normal").Trim().ToLowerInvariant();
        return raw switch
        {
            "normal" => group && element.Attribute("mix-blend-mode") == null && Attr(element, "isolation", "auto") != "isolate" ? BlendMode.PassThrough : BlendMode.Normal,
            "multiply" => BlendMode.Multiply,
            "screen" => BlendMode.Screen,
            "overlay" => BlendMode.Overlay,
            "darken" => BlendMode.Darken,
            "lighten" => BlendMode.Lighten,
            "color-dodge" => BlendMode.ColorDodge,
            "color-burn" => BlendMode.ColorBurn,
            "hard-light" => BlendMode.HardLight,
            "soft-light" => BlendMode.SoftLight,
            "difference" => BlendMode.Difference,
            "exclusion" => BlendMode.Exclusion,
            "hue" => BlendMode.Hue,
            "saturation" => BlendMode.Saturation,
            "color" => BlendMode.Color,
            "luminosity" => BlendMode.Luminosity,
            "plus-lighter" or "plus-darker" => BlendMode.LinearDodge,
            _ => group ? BlendMode.PassThrough : BlendMode.Normal
        };
    }

    /// <summary>Whether a value is an explicit mix-blend-mode that the layer tree must carry.</summary>
    private static bool HasBlend(XElement element) => element.Attribute("mix-blend-mode") is { } value &&
        value.Value.Trim() is not ("" or "normal" or "inherit");

    private static float Length(string value) => Length(value, 16);
    private static float Length(string value, float emSize)
    {
        value = value.Trim();
        if (value.Length == 0 || value.EndsWith('%')) return float.NaN;
        var lower = value.ToLowerInvariant();
        float factor;
        int suffix;
        if (lower.EndsWith("rem")) { factor = 16; suffix = 3; }
        else if (lower.EndsWith("em")) { factor = emSize; suffix = 2; }
        else if (lower.EndsWith("ex")) { factor = emSize * .5f; suffix = 2; }
        else if (lower.EndsWith("ch")) { factor = emSize * .5f; suffix = 2; }
        else if (lower.EndsWith("px")) { factor = 1; suffix = 2; }
        else if (lower.EndsWith("pt")) { factor = 96f / 72; suffix = 2; }
        else if (lower.EndsWith("pc")) { factor = 16; suffix = 2; }
        else if (lower.EndsWith("in")) { factor = 96; suffix = 2; }
        else if (lower.EndsWith("mm")) { factor = 96f / 25.4f; suffix = 2; }
        else if (lower.EndsWith("cm")) { factor = 96f / 2.54f; suffix = 2; }
        else if (lower.EndsWith("q")) { factor = 96f / 25.4f / 4; suffix = 1; }
        else { factor = 1; suffix = 0; }
        return float.TryParse(value[..^suffix], NumberStyles.Float, CultureInfo.InvariantCulture, out var length)
            ? length * factor : float.NaN;
    }

    private static float Length(XElement element, string name, float fallback, float emSize = 16) =>
        element.Attribute(name) is { } value ? Length(value.Value, emSize) : fallback;

    private static float Fraction(string value, float emSize = 16)
    {
        value = value.Trim();
        return value.EndsWith('%') ? Length(value[..^1], emSize) / 100 : Length(value, emSize);
    }

    private static float[] Values(string? input) => Regex.Matches(input ?? "", @"[-+]?(?:\d*\.\d+|\d+\.?)(?:[eE][-+]?\d+)?")
        .Select(match => float.Parse(match.Value, CultureInfo.InvariantCulture)).ToArray();

    // Reads an absolute or percentage length against the current SVG viewport.
    private static float ResolveLength(XElement element, string name, float fallback, bool horizontal, Viewport viewport, float emSize = 16)
    {
        if (element.Attribute(name) is not { } raw) return fallback;
        var value = raw.Value.Trim();
        if (value.EndsWith('%'))
        {
            var number = Length(value[..^1], emSize);
            return number * (horizontal ? viewport.Width : viewport.Height) / 100;
        }
        return Length(value, emSize);
    }

    private static float ResolveRadiusPercent(XElement element, string name, float fallback, Viewport viewport, float emSize = 16)
    {
        if (element.Attribute(name) is not { } raw) return fallback;
        var value = raw.Value.Trim();
        if (value.EndsWith('%'))
        {
            var number = Length(value[..^1], emSize);
            return number * viewport.Diagonal / 100;
        }
        return Length(value, emSize);
    }

    private static float AngleDegrees(string raw)
    {
        raw = raw.Trim().ToLowerInvariant();
        float value;
        if (raw.EndsWith("deg")) value = Length(raw[..^3]);
        else if (raw.EndsWith("grad")) value = Length(raw[..^4]) * .9f;
        else if (raw.EndsWith("rad")) value = Length(raw[..^3]) * 180 / MathF.PI;
        else if (raw.EndsWith("turn")) value = Length(raw[..^4]) * 360;
        else value = Length(raw);
        return value;
    }

    private static bool Color(string value, string alpha, out uint? color, string? currentColor = null)
    {
        color = null;
        value = value.Trim();
        if (currentColor != null && value.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) value = currentColor;
        value = value.ToLowerInvariant();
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
        var open = value.IndexOf('(');
        if (open > 0 && value.EndsWith(')') && value[..open] is "rgb" or "rgba" or "hsl" or "hsla")
        {
            var function = value[..open];
            var parts = value[(open + 1)..^1].Split([',', ' ', '/', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is not (3 or 4)) return false;
            static float Number(string raw)
            {
                if (raw.EndsWith('%')) { var percent = Length(raw[..^1]); return float.IsFinite(percent) ? percent / 100 : float.NaN; }
                var converted = Length(raw);
                return float.IsFinite(converted) ? converted : float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var plain) ? plain : float.NaN;
            }
            static float Alpha(string raw)
            {
                if (raw.EndsWith('%')) { var percent = Length(raw[..^1]); return float.IsFinite(percent) ? percent / 100 : float.NaN; }
                var number = float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var plain) ? plain : Length(raw);
                return float.IsFinite(number) ? number : float.NaN;
            }
            byte Channel(float normalized) => (byte)Math.Round(255 * Math.Clamp(normalized, 0, 1));
            if (function is "rgb" or "rgba")
            {
                var channels = new float[3];
                for (var i = 0; i < 3; i++)
                {
                    if (parts[i].EndsWith('%')) channels[i] = Number(parts[i]);
                    else channels[i] = Number(parts[i]) / 255;
                }
                if (channels.Any(c => !float.IsFinite(c))) return false;
                var a = parts.Length == 4 ? Alpha(parts[3]) : 1f;
                if (!float.IsFinite(a)) return false;
                parsed = new SKColor(Channel(channels[0]), Channel(channels[1]), Channel(channels[2]), Channel(a));
            }
            else
            {
                var hue = AngleDegrees(parts[0]);
                var saturation = parts[1].EndsWith('%') ? Number(parts[1]) : Number(parts[1]) / 100;
                var lightness = parts[2].EndsWith('%') ? Number(parts[2]) : Number(parts[2]) / 100;
                if (!float.IsFinite(hue) || !float.IsFinite(saturation) || !float.IsFinite(lightness)) return false;
                var a = parts.Length == 4 ? Alpha(parts[3]) : 1f;
                if (!float.IsFinite(a)) return false;
                var (r, g, b) = Hsl(hue, Math.Clamp(saturation, 0, 1), Math.Clamp(lightness, 0, 1));
                parsed = new SKColor((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255), Channel(a));
            }
        }
        else if (!SKColor.TryParse(value, out parsed)) return false;
        color = (uint)parsed.WithAlpha((byte)Math.Round(parsed.Alpha * factor));
        return true;

        static (float R, float G, float B) Hsl(float hue, float saturation, float lightness)
        {
            hue = ((hue % 360) + 360) % 360 / 360;
            if (saturation == 0) return (lightness, lightness, lightness);
            float q = lightness < .5f ? lightness * (1 + saturation) : lightness + saturation - lightness * saturation;
            float p = 2 * lightness - q;
            static float HueToRgb(float p, float q, float t)
            {
                if (t < 0) t += 1;
                if (t > 1) t -= 1;
                if (t < 1f / 6) return p + (q - p) * 6 * t;
                if (t < .5f) return q;
                if (t < 2f / 3) return p + (q - p) * (2f / 3 - t) * 6;
                return p;
            }
            return (HueToRgb(p, q, hue + 1f / 3), HueToRgb(p, q, hue), HueToRgb(p, q, hue - 1f / 3));
        }
    }

    private static readonly Regex PaintUrl = new(@"^\s*url\(\s*[""']?#([^""')]+)[""']?\s*\)\s*(.*)$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.NonBacktracking);

    private static PaintStatus Paint(string value, string alpha, IReadOnlyDictionary<string, XElement> definitions, SKRect ink, Viewport viewport,
        string currentColor, out uint? color, out Func<SKRect, VectorGradient>? gradient)
    {
        gradient = null;
        value = value.Trim();
        var reference = PaintUrl.Match(value);
        if (!reference.Success)
            return Color(value, alpha, out color, currentColor) ? PaintStatus.Ok : PaintStatus.Invalid;
        color = null;
        var fallback = reference.Groups[2].Value.Trim();
        var id = reference.Groups[1].Value;
        if (!definitions.TryGetValue(id, out var definition))
            return fallback.Length != 0 ? (Color(fallback, alpha, out color, currentColor) ? PaintStatus.Ok : PaintStatus.Invalid) : PaintStatus.Ok;
        if (definition.Name.LocalName is not ("linearGradient" or "radialGradient"))
        {
            // Simple patterns expand to paths before reaching the single-paint reader.
            return definition.Name.LocalName is "pattern" or "meshgradient" ? PaintStatus.Unsupported : PaintStatus.Invalid;
        }
        var opacity = Fraction(alpha);
        if (!float.IsFinite(opacity) || opacity is < 0 or > 1) return PaintStatus.Invalid;
        if (!Gradient(definition, definitions, ink, viewport, currentColor, opacity, out var parsedGradient, out var solid))
            return fallback.Length != 0 && Color(fallback, alpha, out color, currentColor) ? PaintStatus.Ok : PaintStatus.Invalid;
        if (solid is { } valueColor) { color = valueColor; return PaintStatus.Ok; }
        if (parsedGradient is not { } factory) return PaintStatus.Ok; // zero stops paint nothing
        color = 0xFFFFFFFF;
        gradient = factory;
        return PaintStatus.Ok;

        static bool Gradient(XElement gradientElement, IReadOnlyDictionary<string, XElement> all, SKRect ink, Viewport viewport, string currentColor,
            float opacity, out Func<SKRect, VectorGradient>? factory, out uint? solid)
        {
            factory = null;
            solid = null;
            var chain = new List<XElement>();
            XElement current = gradientElement;
            while (true)
            {
                var href = current.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value;
                if (chain.Count >= 16 || chain.Contains(current) || current.Name.LocalName is not ("linearGradient" or "radialGradient"))
                    return false;
                chain.Add(current);
                if (href == null) break;
                if (!href.StartsWith('#')) return false;
                if (!all.TryGetValue(href[1..], out var next)) return false;
                current = next;
            }
            string? Attribute(string key) => chain.Select(e => (string?)e.Attribute(key)).FirstOrDefault(v => v != null);
            if (!TryTransform(Attribute("gradientTransform"), out var transform)) return false;
            var spread = (Attribute("spreadMethod") ?? "pad").Trim().ToLowerInvariant() switch
            {
                "pad" => GradientSpread.Pad, "reflect" => GradientSpread.Reflect, "repeat" => GradientSpread.Repeat, _ => (GradientSpread?)null
            };
            if (spread is not { } spreadMode) return false;
            var units = Attribute("gradientUnits") ?? "objectBoundingBox";
            if (units is not ("objectBoundingBox" or "userSpaceOnUse")) return false;
            var relative = units != "userSpaceOnUse";
            var radial = chain[0].Name.LocalName == "radialGradient";
            if (relative)
                transform = SKMatrix.Concat(new SKMatrix(ink.Width, 0, ink.Left, 0, ink.Height, ink.Top, 0, 0, 1), transform);
            float Position(string attr, string defaultValue)
            {
                var raw = Attribute(attr) ?? defaultValue;
                if (relative) return Fraction(raw);
                if (!raw.TrimEnd().EndsWith('%')) return Length(raw);
                return Fraction(raw) * (attr switch
                {
                    "y1" or "y2" or "cy" or "fy" => viewport.Height,
                    "r" or "fr" => viewport.Diagonal,
                    _ => viewport.Width
                });
            }
            var stops = chain.FirstOrDefault(e => e.HasElements)?.Elements().Take(65).ToArray() ?? [];
            if (stops.Length > 64) return false;
            if (stops.Any(stop => stop.Name != SvgNamespace + "stop")) return false;
            if (stops.Length == 0) { solid = null; factory = null; return true; }
            var colors = new List<GradientColorStop>(stops.Length);
            var alphas = new List<GradientOpacityStop>(stops.Length);
            float last = 0;
            foreach (var stop in stops)
            {
                string Get(string key, string fallback) => (string?)stop.Attribute(key) ?? fallback;
                var offset = Fraction((string?)stop.Attribute("offset") ?? "0");
                if (!float.IsFinite(offset) || !Color(Get("stop-color", "black"), Get("stop-opacity", "1"), out var stopColor, currentColor)
                    || stopColor is not { } rgba) return false;
                last = Math.Clamp(offset, last, 1);
                colors.Add(new(last, rgba | 0xFF000000));
                alphas.Add(new(last, (rgba >> 24) / 255.0 * opacity));
            }
            if (colors.Count == 1)
            {
                var rgba = (colors[0].Color & 0x00FFFFFF) | (uint)Math.Round(255 * Math.Clamp(alphas[0].Opacity, 0, 1)) << 24;
                solid = rgba;
                return true;
            }
            var ramp = new GradientRamp { Colors = colors.ToArray(), Opacities = alphas.ToArray() };
            if (!radial)
            {
                var start = new SKPoint(Position("x1", "0%"), Position("y1", "0%"));
                var end = new SKPoint(Position("x2", "100%"), Position("y2", "0%"));
                var from = transform.MapPoint(start);
                var to = transform.MapPoint(end);
                // Project the gradient normal, not just its endpoints, through an affine transform.
                var delta = end - start;
                var across = transform.MapPoint(start + new SKPoint(-delta.Y, delta.X)) - from;
                var along = to - from;
                if (!float.IsFinite(from.X) || !float.IsFinite(from.Y) || !float.IsFinite(to.X) || !float.IsFinite(to.Y)) return false;
                if (transform != SKMatrix.Identity && across.LengthSquared > 0)
                {
                    var normal = new SKPoint(across.Y, -across.X);
                    var factor = (along.X * normal.X + along.Y * normal.Y) / (normal.X * normal.X + normal.Y * normal.Y);
                    to = from + new SKPoint(normal.X * factor, normal.Y * factor);
                }
                if (Math.Abs(to.X - from.X) + Math.Abs(to.Y - from.Y) < 1e-5f)
                {
                    solid = (colors[^1].Color & 0x00FFFFFF) | (uint)Math.Round(255 * Math.Clamp(alphas[^1].Opacity, 0, 1)) << 24;
                    return true;
                }
                var x1 = from.X; var y1 = from.Y; var x2 = to.X; var y2 = to.Y;
                factory = rect => new VectorGradient(ramp, false)
                {
                    Endpoints = new(((double)x1 - rect.Left) / rect.Width, ((double)y1 - rect.Top) / rect.Height,
                        ((double)x2 - rect.Left) / rect.Width, ((double)y2 - rect.Top) / rect.Height) { IsShapePaint = true },
                    Spread = spreadMode
                };
                return true;
            }
            var cx = Position("cx", "50%");
            var cy = Position("cy", "50%");
            var radius = Position("r", "50%");
            if (!float.IsFinite(cx) || !float.IsFinite(cy) || !float.IsFinite(radius) || radius <= 0) return false;
            var fx = Position("fx", cx.ToString("R", CultureInfo.InvariantCulture));
            var fy = Position("fy", cy.ToString("R", CultureInfo.InvariantCulture));
            var fr = Position("fr", "0");
            if (!float.IsFinite(fx) || !float.IsFinite(fy) || !float.IsFinite(fr) || fr < 0) return false;
            var center = transform.MapPoint(new SKPoint(cx, cy));
            var focal = transform.MapPoint(new SKPoint(fx, fy));
            // The image of the outer circle under the full affine transform: two conjugate radius vectors.
            var u = new SKPoint(transform.ScaleX * radius, transform.SkewY * radius);
            var v = new SKPoint(transform.SkewX * radius, transform.ScaleY * radius);
            if (!float.IsFinite(center.X) || !float.IsFinite(center.Y) || !float.IsFinite(u.X) || !float.IsFinite(u.Y) ||
                !float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(focal.X) || !float.IsFinite(focal.Y)) return false;
            if (u.LengthSquared + v.LengthSquared < 1e-10f) return false;
            var circular = Math.Abs(u.Length - v.Length) <= 1e-3f * Math.Max(u.Length, v.Length) && Math.Abs(u.X * v.X + u.Y * v.Y) <= 1e-3f * u.Length * v.Length;
            var centered = Math.Abs(focal.X - center.X) + Math.Abs(focal.Y - center.Y) <= 1e-4f * Math.Max(1e-4f, u.Length);
            var hasFocal = !centered || fr > 1e-5f;
            factory = rect =>
            {
                var gradient = new VectorGradient(ramp, true)
                {
                    Endpoints = new(((double)center.X - rect.Left) / rect.Width, ((double)center.Y - rect.Top) / rect.Height,
                        ((double)center.X + u.X - rect.Left) / rect.Width, ((double)center.Y + u.Y - rect.Top) / rect.Height) { IsShapePaint = true },
                    Spread = spreadMode
                };
                if (!circular)
                    gradient = gradient with { MinorX = (double)v.X / rect.Width, MinorY = (double)v.Y / rect.Height };
                if (hasFocal)
                    gradient = gradient with
                    {
                        FocalX = ((double)focal.X - rect.Left) / rect.Width, FocalY = ((double)focal.Y - rect.Top) / rect.Height,
                        FocalRadius = Math.Clamp(fr / radius, 0, 1)
                    };
                return gradient;
            };
            return true;
        }
    }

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
