using System.Xml.Linq;
using Layka.Model;
using SkiaSharp;

namespace Layka.IO;

public static partial class SvgImporter
{
    private static SvgFilter? ReadFilter(XElement definition, SKMatrix matrix, SKRect? box, Viewport viewport)
    {
        var relative = Attr(definition, "filterUnits", "objectBoundingBox") == "objectBoundingBox";
        var relativeSteps = Attr(definition, "primitiveUnits", "userSpaceOnUse") == "objectBoundingBox";
        if ((relative || relativeSteps) && (box == null || !FiniteRect(box.Value))) return null;
        var units = relative ? new Viewport(1, 1) : viewport;
        var region = SKRect.Create(ResolveLength(definition, "x", -.1f * units.Width, true, units),
            ResolveLength(definition, "y", -.1f * units.Height, false, units),
            ResolveLength(definition, "width", 1.2f * units.Width, true, units),
            ResolveLength(definition, "height", 1.2f * units.Height, false, units));
        if (!FiniteRect(region)) return null;
        if (relative) region = BoxMatrix(box!.Value).MapRect(region);
        region = matrix.MapRect(region);
        if (relativeSteps) matrix = SKMatrix.Concat(matrix, BoxMatrix(box!.Value));
        var scaleX = new SKPoint(matrix.ScaleX, matrix.SkewY).Length;
        var scaleY = new SKPoint(matrix.ScaleY, matrix.SkewX).Length;
        var scaleZ = MathF.Sqrt((scaleX * scaleX + scaleY * scaleY) * .5f);
        if (!(scaleX > 0 && scaleY > 0) || !float.IsFinite(scaleZ)) return null;
        var steps = new List<SvgStep>();
        var results = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["SourceGraphic"] = SvgFilter.Graphic, ["SourceAlpha"] = SvgFilter.Alpha
        };
        int Source(XElement e, string key, int fallback) =>
            e.Attribute(key) is { } a ? results.GetValueOrDefault(a.Value.Trim(), int.MinValue) : fallback;

        var space = definition.AncestorsAndSelf().Attributes("color-interpolation-filters").FirstOrDefault()?.Value ?? "linearRGB";
        var linear = space != "sRGB";
        foreach (var p in definition.Elements())
        {
            var first = steps.Count;
            var primitiveSpace = Attr(p, "color-interpolation-filters", space);
            if (primitiveSpace is not ("linearRGB" or "sRGB" or "auto")) return null;
            if (steps.Count >= SvgFilter.MaxSteps || p.Name.Namespace != SvgNamespace ||
                p.Attributes().Any(a => a.Name.LocalName is "x" or "y" or "width" or "height")) return null;
            var input = Source(p, "in", steps.Count - 1);
            var other = Source(p, "in2", SvgFilter.Graphic);
            SvgStep step;
            switch (p.Name.LocalName)
            {
                case "feTurbulence":
                    var freq = Values(Attr(p, "baseFrequency", "0"));
                    var kind = Attr(p, "type", "turbulence");
                    var stitch = Attr(p, "stitchTiles", "noStitch");
                    if (freq.Length is < 1 or > 2 || kind is not ("turbulence" or "fractalNoise") ||
                        stitch is not ("stitch" or "noStitch") || !int.TryParse(Attr(p, "numOctaves", "1"), out var count))
                        return null;
                    step = new(SvgOperation.Turbulence, -1, -1)
                    {
                        X = freq[0] / scaleX, Y = freq[^1] / scaleY,
                        Noise = new(count, Length(p, "seed", 0), stitch == "stitch", kind == "fractalNoise")
                    };
                    break;
                case "feDisplacementMap":
                    var channelX = Attr(p, "xChannelSelector", "A");
                    var channelY = Attr(p, "yChannelSelector", "A");
                    if (channelX.Length != 1 || channelY.Length != 1) return null;
                    step = new(SvgOperation.DisplacementMap, input, other)
                    {
                        X = Length(p, "scale", 0) * scaleZ, Mode = channelX + channelY
                    };
                    break;
                case "feDiffuseLighting":
                case "feSpecularLighting":
                    if (p.Elements().Take(2).ToArray() is not [var light] || light.Name.Namespace != SvgNamespace ||
                        p.Attribute("kernelUnitLength") != null ||
                        !Color(Attr(p, "lighting-color", "white"), "1", out var colorLight) || colorLight == null)
                        return null;
                    var specular = p.Name.LocalName == "feSpecularLighting";
                    var distant = light.Name.LocalName == "feDistantLight";
                    var position = matrix.MapPoint(Length(light, "x", 0), Length(light, "y", 0)) - region.Location;
                    var target = matrix.MapPoint(Length(light, "pointsAtX", 0), Length(light, "pointsAtY", 0)) - region.Location;
                    step = new(specular ? SvgOperation.SpecularLighting : SvgOperation.DiffuseLighting, input, -1)
                    {
                        Color = colorLight.Value,
                        X = Length(p, "surfaceScale", 1) * scaleZ,
                        Y = Length(p, specular ? "specularConstant" : "diffuseConstant", 1),
                        Light = new(light.Name.LocalName,
                            distant ? Length(light, "azimuth", 0) + MathF.Atan2(matrix.SkewY, matrix.ScaleX) * 180 / MathF.PI : position.X,
                            distant ? Length(light, "elevation", 0) : position.Y, Length(light, "z", 0) * scaleZ,
                            target.X, target.Y, Length(light, "pointsAtZ", 0) * scaleZ,
                            Length(light, "specularExponent", 1), Length(light, "limitingConeAngle", 90),
                            specular ? Length(p, "specularExponent", 1) : 1)
                    };
                    break;
                case "feFlood":
                    if (!Color(Attr(p, "flood-color", "black"), Attr(p, "flood-opacity", "1"), out var color) ||
                        color == null) return null;
                    step = new(SvgOperation.Flood, -1, -1) { Color = color.Value };
                    break;
                case "feDropShadow":
                    // Expand a chained drop shadow so its input and output can both be reused.
                    if (!Color(Attr(p, "flood-color", "black"), Attr(p, "flood-opacity", "1"), out var ink) ||
                        ink == null || steps.Count + 5 > SvgFilter.MaxSteps) return null;
                    var sigma = Values(Attr(p, "stdDeviation", "2"));
                    if (sigma.Length is < 1 or > 2) return null;
                    var x = Length(p, "dx", 2);
                    var y = Length(p, "dy", 2);
                    steps.Add(new(SvgOperation.Blur, input, -1) { X = sigma[0] * scaleX, Y = sigma[^1] * scaleY });
                    steps.Add(new(SvgOperation.Offset, steps.Count - 1, -1)
                    {
                        X = matrix.ScaleX * x + matrix.SkewX * y,
                        Y = matrix.SkewY * x + matrix.ScaleY * y
                    });
                    steps.Add(new(SvgOperation.Flood, -1, -1) { Color = ink.Value });
                    steps.Add(new(SvgOperation.Composite, steps.Count - 1, steps.Count - 2) { Mode = "in" });
                    step = new(SvgOperation.Composite, input, steps.Count - 1) { Mode = "over" };
                    break;
                case "feOffset":
                    var dx = Length(p, "dx", 0);
                    var dy = Length(p, "dy", 0);
                    step = new(SvgOperation.Offset, input, -1)
                    {
                        X = matrix.ScaleX * dx + matrix.SkewX * dy,
                        Y = matrix.SkewY * dx + matrix.ScaleY * dy
                    };
                    break;
                case "feGaussianBlur":
                case "feMorphology":
                    var blur = p.Name.LocalName == "feGaussianBlur";
                    var radius = Values(Attr(p, blur ? "stdDeviation" : "radius", "0"));
                    if (radius.Length is < 1 or > 2 || Attr(p, "edgeMode", "none") != "none") return null;
                    var op = blur ? SvgOperation.Blur : Attr(p, "operator", "erode") == "dilate" ? SvgOperation.Dilate : SvgOperation.Erode;
                    step = new(op, input, -1) { X = radius[0] * scaleX, Y = radius[^1] * scaleY };
                    break;
                case "feColorMatrix":
                    var values = Values((string?)p.Attribute("values"));
                    switch (Attr(p, "type", "matrix"))
                    {
                        case "matrix" when values.Length == 20: break;
                        case "luminanceToAlpha":
                            values = [0,0,0,0,0, 0,0,0,0,0, 0,0,0,0,0, .2126f,.7152f,.0722f,0,0];
                            break;
                        case "hueRotate" when values.Length == 1:
                            var angle = values[0] * MathF.PI / 180;
                            var c = MathF.Cos(angle);
                            var t = MathF.Sin(angle);
                            values = [
                                .213f+.787f*c-.213f*t, .715f-.715f*c-.715f*t, .072f-.072f*c+.928f*t, 0,0,
                                .213f-.213f*c+.143f*t, .715f+.285f*c+.140f*t, .072f-.072f*c-.283f*t, 0,0,
                                .213f-.213f*c-.787f*t, .715f-.715f*c+.715f*t, .072f+.928f*c+.072f*t, 0,0,
                                0,0,0,1,0];
                            break;
                        case "saturate" when values.Length == 1:
                            var s = values[0];
                            float r = .213f * (1 - s), g = .715f * (1 - s), b = .072f * (1 - s);
                            values = [r+s,g,b,0,0, r,g+s,b,0,0, r,g,b+s,0,0, 0,0,0,1,0];
                            break;
                        default: return null;
                    }
                    step = new(SvgOperation.Matrix, input, -1) { Values = [.. values] };
                    break;
                case "feBlend":
                    step = new(SvgOperation.Blend, input, other) { Mode = Attr(p, "mode", "normal") };
                    break;
                case "feComposite":
                    var mode = Attr(p, "operator", "over");
                    step = mode == "arithmetic"
                        ? new(SvgOperation.Arithmetic, input, other)
                            { Values = [Length(p, "k1", 0), Length(p, "k2", 0), Length(p, "k3", 0), Length(p, "k4", 0)] }
                        : new(SvgOperation.Composite, input, other) { Mode = mode };
                    break;
                case "feMerge":
                    var previous = steps.Count - 1;
                    var merged = -1;
                    foreach (var item in p.Elements())
                    {
                        if (item.Name != SvgNamespace + "feMergeNode" || steps.Count >= SvgFilter.MaxSteps) return null;
                        var index = Source(item, "in", previous);
                        if (merged == -1) steps.Add(new(SvgOperation.Offset, index, -1));
                        else steps.Add(new(SvgOperation.Composite, index, merged) { Mode = "over" });
                        merged = steps.Count - 1;
                    }
                    if (merged < 0) return null;
                    step = steps[^1];
                    steps.RemoveAt(merged);
                    break;
                default: return null;
            }
            steps.Add(step);
            if ((primitiveSpace != "sRGB") != linear)
                for (int j = first; j < steps.Count; j++) steps[j] = steps[j] with { Linear = !linear };
            if (p.Attribute("result") is { } result) results[result.Value.Trim()] = steps.Count - 1;
        }
        try { return new SvgFilter([.. steps], linear, region.Left, region.Top, region.Width, region.Height).Validated(); }
        catch (InvalidDataException) { return null; }
    }
}
