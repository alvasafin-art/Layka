using System.Collections.Immutable;
using System.Text.Json.Serialization;
using SkiaSharp;

namespace Layka.Model;

// The mask is an ordinary editable child group. Bind by identity so that reordering
// the layer stack never silently changes which artwork supplies coverage.
internal sealed record SvgCoverage(Guid Child, bool Luminance, float X, float Y, float Width, float Height);

internal enum SvgOperation { Flood, Offset, Blur, Matrix, Blend, Composite, Arithmetic, Dilate, Erode,
    Turbulence, DisplacementMap, DiffuseLighting, SpecularLighting }

internal sealed record SvgNoise(int Octaves, float Seed, bool Stitch, bool Fractal);

// Positions are relative to the filter region, in document units. For a distant
// light X and Y are the azimuth and elevation in degrees.
internal sealed record SvgLight(string Kind, float X, float Y, float Z, float TargetX, float TargetY, float TargetZ,
    float Exponent, float Cone, float Shininess)
{
    internal bool Valid => Kind is "feDistantLight" or "fePointLight" or "feSpotLight" &&
        float.IsFinite(X + Y + Z + TargetX + TargetY + TargetZ) && Exponent is >= 0 and <= 128 &&
        Cone is >= 0 and <= 90 && Shininess is >= 1 and <= 128;
}

internal sealed record SvgStep(SvgOperation Op, int Input, int Other)
{
    public float X { get; init; }
    public float Y { get; init; }
    // A primitive can override its filter's working space, even on a shared branch.
    public bool? Linear { get; init; }
    public SvgNoise? Noise { get; init; }
    public SvgLight? Light { get; init; }
    public uint Color { get; init; }
    public string Mode { get; init; } = "";
    public ImmutableArray<float> Values { get; init; } = [];
}

/// <summary>A bounded, topologically ordered SVG filter. Only data survives project IO.</summary>
internal sealed record SvgFilter(ImmutableArray<SvgStep> Steps, bool Linear, float X, float Y, float Width, float Height)
{
    internal const int Graphic = -1, Alpha = -2;
    internal const int MaxSteps = 64;

    internal SvgFilter Resized(float sx, float sy)
    {
        var sz = MathF.Sqrt((sx * sx + sy * sy) * .5f);
        SvgStep Resize(SvgStep step) => step.Op switch
        {
            SvgOperation.Offset or SvgOperation.Blur or SvgOperation.Dilate or SvgOperation.Erode =>
                step with { X = step.X * sx, Y = step.Y * sy },
            SvgOperation.Turbulence => step with { X = step.X / sx, Y = step.Y / sy },
            SvgOperation.DisplacementMap => step with { X = step.X * sz },
            SvgOperation.DiffuseLighting or SvgOperation.SpecularLighting => step with
            {
                X = step.X * sz,
                Light = step.Light is { Kind: not "feDistantLight" } light ? light with
                {
                    X = light.X * sx, Y = light.Y * sy, Z = light.Z * sz,
                    TargetX = light.TargetX * sx, TargetY = light.TargetY * sy, TargetZ = light.TargetZ * sz
                } : step.Light
            },
            _ => step
        };
        return (this with
        {
            X = X * sx, Y = Y * sy, Width = Width * sx, Height = Height * sy,
            Steps = [.. Steps.Select(Resize)]
        }).Validated();
    }

    internal static SKPath ClipOutline(Layer group, VectorPath clip)
    {
        var path = clip.Build(1, 1, closedOnly: false, straightEdges: true);
        var origin = Origin(group);
        path.Offset(origin.X, origin.Y);
        return path;
    }

    // The region follows translations of the artwork.
    internal static SKPoint Origin(Layer group)
    {
        var box = SKRect.Empty;
        foreach (var layer in Document.Flatten(group.Children))
            if (layer.HasPixels) box = box.IsEmpty ? layer.Bounds : SKRect.Union(box, layer.Bounds);
        return new(box.Left, box.Top);
    }

    // Independent branches (for example several shadows of SourceAlpha) share a halo.
    // Accumulate distance only along the longest path to the final output.
    [JsonIgnore] internal float Margin
    {
        get
        {
            Span<float> distance = stackalloc float[MaxSteps];
            for (var i = 0; i < Steps.Length; i++)
            {
                var s = Steps[i];
                var radius = s.Op switch
                {
                    SvgOperation.DisplacementMap => Math.Abs(s.X) * .5f + 2,
                    SvgOperation.DiffuseLighting or SvgOperation.SpecularLighting => 2,
                    SvgOperation.Blur => 3 * Math.Max(s.X, s.Y) + 2,
                    SvgOperation.Offset or SvgOperation.Dilate or SvgOperation.Erode => Math.Max(Math.Abs(s.X), Math.Abs(s.Y)) + 1,
                    _ => 0
                };
                distance[i] = radius + Math.Max(s.Input < 0 ? 0 : distance[s.Input], s.Other < 0 ? 0 : distance[s.Other]);
            }
            return distance[Steps.Length - 1];
        }
    }

    internal SvgFilter Validated()
    {
        static InvalidDataException Invalid() => new("Invalid SVG filter graph.");
        if (Steps.IsDefaultOrEmpty || Steps.Length > MaxSteps || !(Width > 0 && Height > 0) ||
            !float.IsFinite(X + Y + Width + Height)) throw Invalid();
        Span<int> cost = stackalloc int[MaxSteps];
        for (int i = 0; i < Steps.Length; i++)
        {
            var s = Steps[i];
            if (s == null || !Enum.IsDefined(s.Op) || s.Input < Alpha || s.Other < Alpha || s.Input >= i || s.Other >= i ||
                !float.IsFinite(s.X) || !float.IsFinite(s.Y) || s.Values.IsDefault ||
                s.Op is SvgOperation.Dilate or SvgOperation.Erode or SvgOperation.Offset or SvgOperation.Blur or SvgOperation.DisplacementMap &&
                    Math.Max(Math.Abs(s.X), Math.Abs(s.Y)) > 4096 ||
                s.Values.Length != (s.Op == SvgOperation.Matrix ? 20 : s.Op == SvgOperation.Arithmetic ? 4 : 0) ||
                s.Values.Any(v => !float.IsFinite(v) || Math.Abs(v) > 10000) ||
                s.Op == SvgOperation.Turbulence && (s.Noise is not { Octaves: >= 0 and <= 12 } noise ||
                    !float.IsFinite(noise.Seed) || s.X is < 0 or > 10000 || s.Y is < 0 or > 10000) ||
                s.Op == SvgOperation.DisplacementMap && (s.Mode is not { Length: 2 } || s.Mode.Any(c => !"RGBA".Contains(c))) ||
                s.Op is SvgOperation.DiffuseLighting or SvgOperation.SpecularLighting &&
                    (s.Light is not { Valid: true } || s.Y is < 0 or > 10000 || Math.Abs(s.X) > 100000) ||
                s.Op is SvgOperation.Blur or SvgOperation.Erode or SvgOperation.Dilate && (s.X < 0 || s.Y < 0) ||
                s.Op is SvgOperation.Blend or SvgOperation.Composite && !Modes.ContainsKey(s.Mode ?? "")) throw Invalid();
            cost[i] = 1 + (s.Input < 0 ? 0 : cost[s.Input]) + (s.Other < 0 ? 0 : cost[s.Other]);
            if (cost[i] > 2048) throw Invalid();
        }
        if (Margin > 2048) throw Invalid();
        return this;
    }

    internal static readonly IReadOnlyDictionary<string, SKBlendMode> Modes = new Dictionary<string, SKBlendMode>
    {
        ["normal"] = SKBlendMode.SrcOver, ["over"] = SKBlendMode.SrcOver, ["in"] = SKBlendMode.SrcIn,
        ["out"] = SKBlendMode.SrcOut, ["atop"] = SKBlendMode.SrcATop, ["xor"] = SKBlendMode.Xor,
        ["lighter"] = SKBlendMode.Plus, ["multiply"] = SKBlendMode.Multiply, ["screen"] = SKBlendMode.Screen,
        ["overlay"] = SKBlendMode.Overlay, ["darken"] = SKBlendMode.Darken, ["lighten"] = SKBlendMode.Lighten,
        ["color-burn"] = SKBlendMode.ColorBurn, ["color-dodge"] = SKBlendMode.ColorDodge,
        ["hard-light"] = SKBlendMode.HardLight, ["soft-light"] = SKBlendMode.SoftLight,
        ["difference"] = SKBlendMode.Difference, ["exclusion"] = SKBlendMode.Exclusion,
        ["hue"] = SKBlendMode.Hue, ["saturation"] = SKBlendMode.Saturation,
        ["color"] = SKBlendMode.Color, ["luminosity"] = SKBlendMode.Luminosity
    };
}
