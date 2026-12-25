using System.Globalization;
using System.Xml.Linq;
using Layka.Model;
using SkiaSharp;

namespace Layka.IO;

internal sealed partial class SvgExport
{
    private bool WriteMask(Layer plane, XElement node, SvgCoverage coverage)
    {
        var origin = SvgFilter.Origin(plane);
        var id = $"mask{++sequence}";
        var mask = new XElement(Svg + "mask", new XAttribute("id", id),
            new XAttribute("maskUnits", "userSpaceOnUse"),
            new XAttribute("mask-type", coverage.Luminance ? "luminance" : "alpha"),
            new XAttribute("x", origin.X + coverage.X), new XAttribute("y", origin.Y + coverage.Y),
            new XAttribute("width", coverage.Width), new XAttribute("height", coverage.Height));
        if (!Write(plane, mask)) return false;
        definitions.Add(mask);
        node.SetAttributeValue("mask", $"url(#{id})");
        return true;
    }

    private void WriteFilter(Layer group, XElement node, SvgFilter filter)
    {
        var origin = SvgFilter.Origin(group);
        var id = $"filter{++sequence}";
        var definition = new XElement(Svg + "filter", new XAttribute("id", id),
            new XAttribute("filterUnits", "userSpaceOnUse"),
            new XAttribute("color-interpolation-filters", filter.Linear ? "linearRGB" : "sRGB"),
            new XAttribute("x", origin.X + filter.X), new XAttribute("y", origin.Y + filter.Y),
            new XAttribute("width", filter.Width), new XAttribute("height", filter.Height));
        static string Input(int index) => index switch
        {
            SvgFilter.Graphic => "SourceGraphic", SvgFilter.Alpha => "SourceAlpha", _ => $"s{index}"
        };
        for (int i = 0; i < filter.Steps.Length; i++)
        {
            var step = filter.Steps[i];
            var name = step.Op switch
            {
                SvgOperation.Matrix => "feColorMatrix",
                SvgOperation.Blur => "feGaussianBlur",
                SvgOperation.Arithmetic => "feComposite",
                SvgOperation.Erode or SvgOperation.Dilate => "feMorphology",
                _ => "fe" + step.Op
            };
            var e = new XElement(Svg + name, new XAttribute("result", Input(i)));
            if (step.Linear is { } linear) e.SetAttributeValue("color-interpolation-filters", linear ? "linearRGB" : "sRGB");
            if (step.Op is not (SvgOperation.Flood or SvgOperation.Turbulence)) e.SetAttributeValue("in", Input(step.Input));
            if (step.Op is SvgOperation.Blend or SvgOperation.Composite or SvgOperation.Arithmetic or SvgOperation.DisplacementMap)
                e.SetAttributeValue("in2", Input(step.Other));
            switch (step.Op)
            {
                case SvgOperation.Turbulence:
                    var noise = step.Noise!;
                    e.SetAttributeValue("baseFrequency", FormattableString.Invariant($"{step.X} {step.Y}"));
                    e.SetAttributeValue("numOctaves", noise.Octaves);
                    e.SetAttributeValue("seed", noise.Seed);
                    e.SetAttributeValue("type", noise.Fractal ? "fractalNoise" : "turbulence");
                    e.SetAttributeValue("stitchTiles", noise.Stitch ? "stitch" : "noStitch");
                    break;
                case SvgOperation.DisplacementMap:
                    e.SetAttributeValue("scale", step.X);
                    e.SetAttributeValue("xChannelSelector", step.Mode[0].ToString());
                    e.SetAttributeValue("yChannelSelector", step.Mode[1].ToString());
                    break;
                case SvgOperation.DiffuseLighting:
                case SvgOperation.SpecularLighting:
                    var light = step.Light!;
                    var specular = step.Op == SvgOperation.SpecularLighting;
                    e.SetAttributeValue("surfaceScale", step.X);
                    e.SetAttributeValue("lighting-color", $"#{step.Color & 0xffffff:x6}");
                    e.SetAttributeValue(specular ? "specularConstant" : "diffuseConstant", step.Y);
                    if (specular) e.SetAttributeValue("specularExponent", light.Shininess);
                    var source = new XElement(Svg + light.Kind);
                    if (light.Kind == "feDistantLight")
                    {
                        source.SetAttributeValue("azimuth", light.X);
                        source.SetAttributeValue("elevation", light.Y);
                    }
                    else
                    {
                        source.SetAttributeValue("x", origin.X + filter.X + light.X);
                        source.SetAttributeValue("y", origin.Y + filter.Y + light.Y);
                        source.SetAttributeValue("z", light.Z);
                        if (light.Kind == "feSpotLight")
                        {
                            source.SetAttributeValue("pointsAtX", origin.X + filter.X + light.TargetX);
                            source.SetAttributeValue("pointsAtY", origin.Y + filter.Y + light.TargetY);
                            source.SetAttributeValue("pointsAtZ", light.TargetZ);
                            source.SetAttributeValue("specularExponent", light.Exponent);
                            source.SetAttributeValue("limitingConeAngle", light.Cone);
                        }
                    }
                    e.Add(source);
                    break;
                case SvgOperation.Flood:
                    var color = new SKColor(step.Color);
                    e.SetAttributeValue("flood-color", $"#{color.Red:x2}{color.Green:x2}{color.Blue:x2}");
                    e.SetAttributeValue("flood-opacity", color.Alpha / 255f);
                    break;
                case SvgOperation.Offset:
                    e.SetAttributeValue("dx", step.X);
                    e.SetAttributeValue("dy", step.Y);
                    break;
                case SvgOperation.Matrix:
                    e.SetAttributeValue("values", string.Join(" ", step.Values.Select(v => v.ToString(CultureInfo.InvariantCulture))));
                    break;
                case SvgOperation.Arithmetic:
                    e.SetAttributeValue("operator", "arithmetic");
                    for (int k = 0; k < 4; k++) e.SetAttributeValue($"k{k + 1}", step.Values[k]);
                    break;
                case SvgOperation.Composite: e.SetAttributeValue("operator", step.Mode); break;
                case SvgOperation.Blend: e.SetAttributeValue("mode", step.Mode); break;
                case SvgOperation.Blur:
                    e.SetAttributeValue("stdDeviation", FormattableString.Invariant($"{step.X} {step.Y}"));
                    break;
                case SvgOperation.Dilate:
                case SvgOperation.Erode:
                    e.SetAttributeValue("operator", step.Op == SvgOperation.Dilate ? "dilate" : "erode");
                    e.SetAttributeValue("radius", FormattableString.Invariant($"{step.X} {step.Y}"));
                    break;
            }
            definition.Add(e);
        }
        definitions.Add(definition);
        node.SetAttributeValue("filter", $"url(#{id})");
    }
}
