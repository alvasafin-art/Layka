using Layka.Model;
using SkiaSharp;

namespace Layka.Rendering;

public static partial class DocumentRenderer
{
    private static ShadowEffect? VectorShadow(Layer layer) =>
        layer.DrawVector && layer.FillOpacity == 1 && layer.Mask == null && layer.VectorMask == null &&
        layer.Effects?.Visible() is { Count: 1, Shadow: { } shadow } ? shadow : null;

    private static void RenderGroup(Layer layer, Tile content, RenderOptions? options)
    {
        var coverage = layer.SvgCoverage;
        var mask = coverage == null ? null : layer.Children.Find(c => c.Id == coverage.Child);
        if (mask == null) RenderNodes(layer.Children, content, options);
        else RenderNodes(layer.Children.Where(c => c != mask).ToArray(), content, options);

        if (layer.SvgFilter is { } filter) ApplySvgFilter(layer, content, filter);
        if (layer.SvgClip is { } clip)
        {
            using var outline = SvgFilter.ClipOutline(layer, clip);
            using var stencil = content.Sibling();
            using var ink = new SKPaint { IsAntialias = true, Color = SKColors.White };
            stencil.Canvas.DrawPath(outline, ink);
            stencil.Canvas.Flush();
            using var apply = new SKPaint { BlendMode = SKBlendMode.DstIn };
            content.DrawRaw(stencil.Bitmap, apply);
        }
        if (mask == null || !Resolve(mask, options).Visible || coverage == null) return;

        using var plane = content.Sibling();
        var origin = SvgFilter.Origin(mask);
        plane.Canvas.ClipRect(SKRect.Create(origin.X + coverage.X, origin.Y + coverage.Y, coverage.Width, coverage.Height));
        RenderNodes([mask], plane, options);
        plane.Canvas.Flush();
        using var luma = coverage.Luminance ? SKColorFilter.CreateLumaColor() : null;
        using var paint = new SKPaint { BlendMode = SKBlendMode.DstIn, ColorFilter = luma };
        content.DrawRaw(plane.Bitmap, paint);
    }

    private static SKColorChannel Channel(char channel) => channel switch
    {
        'R' => SKColorChannel.R, 'G' => SKColorChannel.G, 'B' => SKColorChannel.B, _ => SKColorChannel.A
    };

    private static SKImageFilter Lighting(SvgStep step, SKImageFilter? input, SKRect region, float scale, bool linear)
    {
        var light = step.Light!;
        var color = new SKColor(step.Color);
        static byte Decode(byte channel) => (byte)Math.Round(Filters.CameraRawPixels.SrgbToLinear(channel / 255d) * 255);
        if (linear) color = new(Decode(color.Red), Decode(color.Green), Decode(color.Blue));
        var height = step.X * scale;
        var specular = step.Op == SvgOperation.SpecularLighting;
        if (light.Kind == "feDistantLight")
        {
            var azimuth = light.X * MathF.PI / 180;
            var elevation = light.Y * MathF.PI / 180;
            var direction = new SKPoint3(MathF.Cos(azimuth) * MathF.Cos(elevation),
                MathF.Sin(azimuth) * MathF.Cos(elevation), MathF.Sin(elevation));
            return specular
                ? SKImageFilter.CreateDistantLitSpecular(direction, color, height, step.Y, light.Shininess, input, region)
                : SKImageFilter.CreateDistantLitDiffuse(direction, color, height, step.Y, input, region);
        }
        var position = new SKPoint3(region.Left + light.X * scale, region.Top + light.Y * scale, light.Z * scale);
        if (light.Kind == "fePointLight")
            return specular
                ? SKImageFilter.CreatePointLitSpecular(position, color, height, step.Y, light.Shininess, input, region)
                : SKImageFilter.CreatePointLitDiffuse(position, color, height, step.Y, input, region);
        var target = new SKPoint3(region.Left + light.TargetX * scale, region.Top + light.TargetY * scale, light.TargetZ * scale);
        return specular
            ? SKImageFilter.CreateSpotLitSpecular(position, target, light.Exponent, light.Cone, color, height, step.Y,
                light.Shininess, input, region)
            : SKImageFilter.CreateSpotLitDiffuse(position, target, light.Exponent, light.Cone, color, height, step.Y, input, region);
    }

    private static void ApplySvgFilter(Layer layer, Tile content, SvgFilter filter)
    {
        // Skia's null input means SourceGraphic. Inputs are shared by index, including named
        // intermediate results used several times by successive inner shadows.
        var scale = content.View.Scale;
        var origin = SvgFilter.Origin(layer);
        var rect = SKRect.Create(origin.X + filter.X, origin.Y + filter.Y, filter.Width, filter.Height);
        if (!content.DocumentBounds.IntersectsWith(rect)) { content.Canvas.Clear(); return; }
        var local = content.Canvas.TotalMatrix.MapRect(rect);
        var nodes = new SKImageFilter?[filter.Steps.Length];
        var converted = new SKImageFilter?[nodes.Length];
        using var toLinear = SKColorFilter.CreateSrgbToLinearGamma();
        using var toSrgb = SKColorFilter.CreateLinearToSrgbGamma();
        using var graphic = SKImageFilter.CreateColorFilter(toLinear);
        using var alphaChannel = SKColorFilter.CreateColorMatrix(new float[] { 0,0,0,0,0, 0,0,0,0,0, 0,0,0,0,0, 0,0,0,1,0 });
        using var alpha = SKImageFilter.CreateColorFilter(alphaChannel);
        SKImageFilter? Input(int index, bool linear)
        {
            if (index == SvgFilter.Alpha) return alpha;
            if (index == SvgFilter.Graphic) return linear ? graphic : null;
            if ((filter.Steps[index].Linear ?? filter.Linear) == linear) return nodes[index];
            return converted[index] ??= SKImageFilter.CreateColorFilter(linear ? toLinear : toSrgb, nodes[index]);
        }
        try
        {
            for (int i = 0; i < nodes.Length; i++)
            {
                var step = filter.Steps[i];
                var linear = step.Linear ?? filter.Linear;
                var input = Input(step.Input, linear);
                var other = Input(step.Other, linear);
                float x = scale * step.X, y = scale * step.Y;
                var values = step.Values;
                switch (step.Op)
                {
                    case SvgOperation.Turbulence:
                        var noise = step.Noise!;
                        var tile = noise.Stitch ? new SKSizeI(Math.Max(1, (int)Math.Round(local.Width)),
                            Math.Max(1, (int)Math.Round(local.Height))) : SKSizeI.Empty;
                        using (var field = noise.Fractal
                            ? SKShader.CreatePerlinNoiseFractalNoise(step.X / scale, step.Y / scale, noise.Octaves, noise.Seed, tile)
                            : SKShader.CreatePerlinNoiseTurbulence(step.X / scale, step.Y / scale, noise.Octaves, noise.Seed, tile))
                        using (var aligned = field.WithLocalMatrix(SKMatrix.CreateTranslation(local.Left, local.Top)))
                            nodes[i] = SKImageFilter.CreateShader(aligned, false, local);
                        break;
                    case SvgOperation.DisplacementMap:
                        // The displacement input is mandatory in Skia, including when in2 is SourceGraphic.
                        using (var identity = other == null ? SKImageFilter.CreateOffset(0, 0) : null)
                            nodes[i] = SKImageFilter.CreateDisplacementMapEffect(Channel(step.Mode[0]), Channel(step.Mode[1]),
                                x, other ?? identity!, input, local);
                        break;
                    case SvgOperation.DiffuseLighting:
                    case SvgOperation.SpecularLighting:
                        nodes[i] = Lighting(step, input, local, scale, linear);
                        break;
                    case SvgOperation.Flood:
                        using (var shader = SKShader.CreateColor(new SKColor(step.Color)))
                        {
                            var flood = SKImageFilter.CreateShader(shader);
                            if (!linear) nodes[i] = flood;
                            else using (flood) nodes[i] = SKImageFilter.CreateColorFilter(toLinear, flood);
                        }
                        break;
                    case SvgOperation.Matrix:
                        using (var matrix = SKColorFilter.CreateColorMatrix(values.AsSpan()))
                            nodes[i] = SKImageFilter.CreateColorFilter(matrix, input);
                        break;
                    case SvgOperation.Offset: nodes[i] = SKImageFilter.CreateOffset(x, y, input); break;
                    case SvgOperation.Blur: nodes[i] = SKImageFilter.CreateBlur(x, y, SKShaderTileMode.Decal, input); break;
                    case SvgOperation.Dilate: nodes[i] = SKImageFilter.CreateDilate(x, y, input); break;
                    case SvgOperation.Erode: nodes[i] = SKImageFilter.CreateErode(x, y, input); break;
                    case SvgOperation.Arithmetic:
                        nodes[i] = SKImageFilter.CreateArithmetic(values[0], values[1], values[2], values[3], true, other, input);
                        break;
                    case SvgOperation.Composite:
                    case SvgOperation.Blend:
                        nodes[i] = SKImageFilter.CreateBlendMode(SvgFilter.Modes[step.Mode], other, input);
                        break;
                }
            }
            using var paint = new SKPaint { ImageFilter = Input(nodes.Length - 1, false), BlendMode = SKBlendMode.Src };
            using var source = content.Sibling();
            content.Canvas.Flush();
            source.DrawRaw(content.Bitmap);
            source.Canvas.Flush();
            content.Canvas.Clear(SKColors.Transparent);
            content.Canvas.Save();
            content.Canvas.ClipRect(rect);
            content.DrawRaw(source.Bitmap, paint);
            content.Canvas.Restore();
        }
        finally
        {
            foreach (var conversion in converted) conversion?.Dispose();
            foreach (var node in nodes) node?.Dispose();
        }
    }
}
