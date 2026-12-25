using Layka.Model;
using Layka.Rendering;
using Layka.Selections;
using SkiaSharp;

namespace Layka.Editing;

public enum ImageInterpolation { Automatic, Nearest, Bilinear, Bicubic, Lanczos }

public enum Anchor { TopLeft, Top, TopRight, Left, Center, Right, BottomLeft, Bottom, BottomRight }

public sealed partial class EditorSession
{
    /// <summary>Crops (or extends) the canvas to a document-space rectangle. Layer pixels outside it are kept.</summary>
    public void Crop(SKRectI rect, string name = "Crop")
    {
        rect = new SKRectI(rect.Left, rect.Top, rect.Left + Math.Clamp(rect.Width, 1, Document.MaxSide), rect.Top + Math.Clamp(rect.Height, 1, Document.MaxSide));
        ValidateCanvasDepth(rect.Width, rect.Height, document.WorkingDepth);
        if (rect == document.Bounds) return;
        Apply(name, () =>
        {
            var shift = SKMatrix.CreateTranslation(-rect.Left, -rect.Top);
            foreach (var layer in document.AllLayers())
            {
                layer.TranslateLayout(-rect.Left, -rect.Top);
                var maskMatrix = layer.MaskMatrix;
                if (layer.HasPixels) layer.Transform = layer.Transform.Translated(-rect.Left, -rect.Top);
                else if (layer.Mask != null && layer.MaskTransform == null) layer.Mask = RemapDocumentMask(layer.Mask, rect.Width, rect.Height, shift, 255);
                if (layer.MaskTransform != null && (!layer.MaskLinked || !layer.HasPixels)) layer.PlaceMask(maskMatrix.PostConcat(shift));
            }
            document.Selection = document.Selection == null ? null : SelectionMask.Remap(document.Selection, rect.Width, rect.Height, shift);
            foreach (var key in document.AlphaChannels.Keys.ToArray()) document.AlphaChannels[key] = SelectionMask.Remap(document.AlphaChannels[key], rect.Width, rect.Height, shift) ?? Pixels.NewMask(rect.Width, rect.Height);
            MapPromptRegions(shift, SKRectI.Create(rect.Width, rect.Height));
            for (var i = 0; i < document.Guides.Count; i++) document.Guides[i] = document.Guides[i].Offset(-rect.Left, -rect.Top);
            document.Width = rect.Width;
            document.Height = rect.Height;
            if (ActiveArtboard?.BackgroundLayerId is { } backgroundId && document.Find(backgroundId) is { } background)
                background.Transform = LayerTransform.Identity(1, 1) with { Width = rect.Width, Height = rect.Height };
        });
        composite = null;
        InvalidateAll();
        LayersChanged?.Invoke();
        SelectionChanged?.Invoke();
    }

    /// <summary>The canvas that takes in every layer's pixels and effects, hidden layers too, since pixels outside the canvas are kept.</summary>
    private SKRectI RevealedBounds()
    {
        var area = document.Bounds;
        foreach (var layer in document.AllLayers().Where(l => l.HasPixels))
            area = Geometry.Union(area, Geometry.RoundOut(layer.VisibleBounds));
        return area;
    }

    public bool CanRevealAll => RevealedBounds() != document.Bounds;

    /// <summary>Image > Reveal All: grows the canvas until every layer shows, the way back from a crop. Returns whether the canvas changed.</summary>
    public bool RevealAll()
    {
        var area = RevealedBounds();
        if (area == document.Bounds) return false;
        if (!DocumentLimits.FitsSurface(area.Width, area.Height))
        {
            Problem?.Invoke($"Revealing every layer would make the canvas {area.Width:N0} × {area.Height:N0}, more than the {DocumentLimits.MaxSide:N0} pixels a side and {DocumentLimits.MaxSurfaceMegapixels} megapixels a canvas can be.");
            return false;
        }
        Crop(area, "Reveal All");
        return true;
    }

    public void ResizeCanvas(int width, int height, Anchor anchor)
    {
        int dx = document.Width - width, dy = document.Height - height;
        var column = (int)anchor % 3;
        var row = (int)anchor / 3;
        var left = column == 0 ? 0 : column == 1 ? dx / 2 : dx;
        var top = row == 0 ? 0 : row == 1 ? dy / 2 : dy;
        Crop(new SKRectI(left, top, left + width, top + height), "Canvas Size");
    }

    /// <summary>Changes print density without resampling the document.</summary>
    public void SetCanvasResolution(double resolution)
    {
        if (!double.IsFinite(resolution)) return;
        resolution = Math.Clamp(resolution, 1, 9600);
        if (resolution == document.Resolution) return;
        Apply("Image Size", () => document.Resolution = resolution);
        LayersChanged?.Invoke();
    }

    /// <summary>Resamples the whole document to a new pixel size.</summary>
    public void ResizeImage(int width, int height, double? resolution = null)
        => ResizeImage(width, height, resolution, ImageInterpolation.Automatic);

    public void ResizeImage(int width, int height, double? resolution, ImageInterpolation interpolation)
    {
        if (!Enum.IsDefined(interpolation)) throw new ArgumentOutOfRangeException(nameof(interpolation));
        width = Math.Clamp(width, 1, Document.MaxSide);
        height = Math.Clamp(height, 1, Document.MaxSide);
        ValidateCanvasDepth(width, height, document.WorkingDepth);
        if (width == document.Width && height == document.Height)
        {
            if (resolution is { } only) SetCanvasResolution(only);
            return;
        }
        double sx = (double)width / document.Width, sy = (double)height / document.Height;
        Apply("Image Size", () =>
        {
            var scale = SKMatrix.CreateScale((float)sx, (float)sy);
            foreach (var layer in document.AllLayers())
            {
                if (layer.Adjustment is Filters.GaussianBlurAdjustment { SvgLinearRgb: not null } blur)
                    layer.Adjustment = blur with { Radius = Math.Min(Filters.GaussianBlurAdjustment.MaxRadius,
                        blur.Radius * Math.Sqrt((sx * sx + sy * sy) / 2)) };
                if (layer.SvgFilter is { } filter) layer.SvgFilter = filter.Resized(scale.ScaleX, scale.ScaleY);
                if (layer.SvgCoverage is { } coverage) layer.SvgCoverage = coverage with
                {
                    X = coverage.X * scale.ScaleX, Y = coverage.Y * scale.ScaleY,
                    Width = coverage.Width * scale.ScaleX, Height = coverage.Height * scale.ScaleY
                };
                if (layer.SvgClip is { } clip)
                    layer.SvgClip = clip with { Nodes = clip.Nodes.Select(n => n with
                    {
                        X = n.X * sx, Y = n.Y * sy, InX = n.InX * sx, InY = n.InY * sy,
                        OutX = n.OutX * sx, OutY = n.OutY * sy
                    }).ToArray() };
                var explicitMask = layer.MaskTransform != null;
                var maskPlacement = layer.MaskMatrix;
                if (layer.HasPixels)
                {
                    var pixels = layer.SourceSize;
                    var t = layer.Transform;
                    if (layer.SvgVector && t.OriginalMap(pixels.Width, pixels.Height) is { } original)
                    {
                        layer.Transform = LayerTransform.FromVectorMatrix(original.Matrix.PostConcat(scale), pixels.Width, pixels.Height);
                    }
                    else if (layer.SvgVector || layer.IsVector && (t.Rotation != 0 || t.Distort != null || layer.Text != null && Math.Abs(sx - sy) > 1e-6)
                        || layer.IsSmartObject || layer.FilterSource != null || layer.VectorMask != null || layer.HasWarp || layer.SceneDepth != null)
                    {
                        // Keep original content pixels intact even when the outer canvas is resized.
                        var scaled = t with { X = t.X * sx, Y = t.Y * sy, Width = t.Width * sx, Height = t.Height * sy,
                            Distort = t.Distort?.Select((v, i) => (float)(v * (i % 2 == 0 ? sx : sy))).ToArray() };
                        if (Math.Abs(sx - sy) > 1e-6 && t.Rotation != 0)
                        {
                            var corners = t.Corners(pixels.Width, pixels.Height);
                            var offsets = new float[8];
                            for (var i = 0; i < 4; i++)
                            {
                                offsets[i * 2] = (float)(corners[i].X * sx - scaled.X - (i is 1 or 2 ? scaled.Width : 0));
                                offsets[i * 2 + 1] = (float)(corners[i].Y * sy - scaled.Y - (i >= 2 ? scaled.Height : 0));
                            }
                            scaled = scaled with { Rotation = 0, FlipHorizontal = false, FlipVertical = false, Distort = offsets };
                        }
                        layer.Transform = scaled;
                    }
                    else if (t.IsPureTranslation(pixels.Width, pixels.Height))
                    {
                        // Unscaled layers are resampled so they stay paintable at full resolution.
                        int w = Math.Max(1, (int)Math.Round(pixels.Width * sx)), h = Math.Max(1, (int)Math.Round(pixels.Height * sy));
                        // Live layers are redrawn from their settings, scaled along with the document.
                        if (layer.Text is { } text && (text.IsBox || Math.Abs(sx - sy) < 1e-6))
                        {
                            layer.Text = text.Scaled(sx, sy);
                            var layout = new Text.TextLayout(layer.Text);
                            (w, h) = (layout.Width, layout.Height);
                            if (layer.IsVector) layer.SetVector(new(w, h), null, layer.Text, document.WorkingDepth, document.Profile);
                            else layer.Pixels = layout.Render(document.WorkingDepth, document.Profile);
                        }
                        else if (layer.Shape is { } shape)
                        {
                            var shapeScale = Math.Min(sx, sy);
                            var path = shape.Path;
                            if (path?.Nodes.Any(node => node.CornerRadius > 0) == true)
                                path = path with { Nodes = path.Nodes.Select(node => node with { CornerRadius = node.CornerRadius * shapeScale }).ToArray() };
                            layer.Shape = shape with { CornerRadius = shape.CornerRadius * shapeScale, Corners = shape.Corners?.Scaled(shapeScale),
                                LineWidth = shape.LineWidth * shapeScale, StrokeWidth = shape.StrokeWidth * shapeScale, Path = path };
                            UpdateShapeSource(layer, layer.Shape, w, h);
                        }
                        else
                        {
                            layer.Text = null; // Stretched unevenly, text can no longer be redrawn from its settings.
                            layer.Pixels = Resample(layer.Pixels!, w, h, interpolation);
                        }
                        if (!explicitMask && layer.Mask != null) layer.Mask = Resample(layer.Mask, w, h, interpolation);
                        layer.Transform = LayerTransform.Identity(w, h) with { X = Math.Round(t.X * sx), Y = Math.Round(t.Y * sy) };
                    }
                    else if (Math.Abs(sx - sy) > 1e-6 && (t.Rotation != 0 || t.Distort != null))
                    {
                        // Stretching a turned layer unevenly shears it, which a layer's placement cannot express, so
                        // the layer is drawn out at its current placement and those pixels are resampled instead.
                        var bounds = Geometry.RoundOut(layer.Bounds);
                        int w = Math.Max(1, (int)Math.Round(bounds.Width * sx)), h = Math.Max(1, (int)Math.Round(bounds.Height * sy));
                        CheckResampleSize(bounds.Width, bounds.Height, layer.Pixels!.Info.BytesPerPixel);
                        CheckResampleSize(w, h, layer.Pixels!.Info.BytesPerPixel);
                        var plain = layer.Clone();
                        plain.Visible = true; plain.Opacity = 1; plain.Blend = BlendMode.Normal; plain.Clipped = false; plain.Mask = null;
                        plain.BlendIf = new();
                        plain.Effects = null;
                        plain.FillOpacity = 1;
                        using var drawn = DocumentRenderer.RenderLayers(document, [plain], bounds);
                        if (!explicitMask && layer.Mask != null)
                        {
                            using var maskDrawn = Pixels.NewMask(bounds.Width, bounds.Height);
                            using (var canvas = new SKCanvas(maskDrawn))
                            {
                                canvas.Translate(-bounds.Left, -bounds.Top);
                                var maskMatrix = DocumentRenderer.MaskMatrix(layer);
                                canvas.Concat(in maskMatrix);
                                canvas.DrawImage(Pixels.ImageOf(layer.Mask), 0, 0, new SKSamplingOptions(SKFilterMode.Linear));
                            }
                            layer.Mask = Resample(maskDrawn, w, h, interpolation);
                        }
                        layer.Pixels = Resample(drawn, w, h, interpolation);
                        layer.Shape = null;
                        layer.Text = null;
                        layer.Transform = LayerTransform.Identity(w, h) with { X = Math.Round(bounds.Left * sx), Y = Math.Round(bounds.Top * sy) };
                    }
                    else
                    {
                        layer.Transform = t with
                        {
                            X = t.X * sx, Y = t.Y * sy, Width = t.Width * sx, Height = t.Height * sy,
                            Distort = t.Distort?.Select((v, i) => (float)(v * (i % 2 == 0 ? sx : sy))).ToArray()
                        };
                    }
                }
                else if (layer.Mask != null && !explicitMask) layer.Mask = RemapDocumentMask(layer.Mask, width, height, scale, 0);
                if (explicitMask) layer.PlaceMask(maskPlacement.PostConcat(scale));
            }
            document.Selection = document.Selection == null ? null : SelectionMask.Remap(document.Selection, width, height, scale);
            foreach (var key in document.AlphaChannels.Keys.ToArray()) document.AlphaChannels[key] = SelectionMask.Remap(document.AlphaChannels[key], width, height, scale) ?? Pixels.NewMask(width, height);
            MapPromptRegions(scale, SKRectI.Create(width,height));
            for (var i = 0; i < document.Guides.Count; i++) document.Guides[i] = document.Guides[i].Scaled(sx, sy);
            document.Width = width;
            document.Height = height;
            if (resolution is { } dpi) document.Resolution = Math.Clamp(dpi, 1, 9600);
        });
        composite = null;
        InvalidateAll();
        LayersChanged?.Invoke();
        SelectionChanged?.Invoke();
    }

    public static SKBitmap Resample(SKBitmap source, int width, int height)
        => Resample(source, width, height, ImageInterpolation.Automatic);

    public static SKBitmap Resample(SKBitmap source, int width, int height, ImageInterpolation interpolation)
    {
        CheckResampleSize(width, height, source.Info.BytesPerPixel);
        var result = Pixels.NewLike(source, width, height);
        try
        {
            if (interpolation == ImageInterpolation.Lanczos)
            {
                LanczosResampler.Scale(source, result);
                return result;
            }
            var sampling = interpolation switch
            {
                ImageInterpolation.Nearest => new SKSamplingOptions(SKFilterMode.Nearest),
                ImageInterpolation.Bilinear => new SKSamplingOptions(SKFilterMode.Linear),
                ImageInterpolation.Automatic when width < source.Width || height < source.Height
                    => new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear),
                ImageInterpolation.Automatic or ImageInterpolation.Bicubic => new SKSamplingOptions(SKCubicResampler.CatmullRom),
                _ => throw new ArgumentOutOfRangeException(nameof(interpolation))
            };
            if (!source.ScalePixels(result, sampling)) throw new InvalidOperationException("The image could not be resampled.");
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    internal const string ResampleSizeError = "Resizing this image would make a layer exceed the supported dimensions or memory.";

    private static void CheckResampleSize(int width, int height, int bytesPerPixel)
    {
        if (!DocumentLimits.FitsSurface(width, height, bytesPerPixel))
            throw new InvalidOperationException(ResampleSizeError);
    }

    internal static SKBitmap RemapDocumentMask(SKBitmap mask, int width, int height, SKMatrix matrix, byte fill)
    {
        var result = Pixels.NewMask(width, height, fill);
        using var canvas = new SKCanvas(result);
        canvas.SetMatrix(in matrix);
        using var paint = new SKPaint { BlendMode = SKBlendMode.Src };
        canvas.DrawImage(Pixels.ImageOf(mask), 0, 0, new SKSamplingOptions(SKFilterMode.Linear), paint);
        return result;
    }

    public void FlipCanvas(bool horizontally)
    {
        Apply(horizontally ? "Flip Canvas Horizontal" : "Flip Canvas Vertical", () =>
        {
            var mirror = horizontally
                ? SKMatrix.CreateScale(-1, 1, document.Width / 2f, 0)
                : SKMatrix.CreateScale(1, -1, 0, document.Height / 2f);
            foreach (var layer in document.AllLayers())
            {
                var maskPlacement = layer.MaskMatrix;
                if (layer.HasPixels) layer.Transform = Mirror(layer.Transform, horizontally, horizontally ? document.Width : document.Height);
                else if (layer.Mask != null && layer.MaskTransform == null) layer.Mask = RemapDocumentMask(layer.Mask, document.Width, document.Height, mirror, 255);
                if (layer.MaskTransform != null && (!layer.MaskLinked || !layer.HasPixels)) layer.PlaceMask(maskPlacement.PostConcat(mirror));
            }
            MapPromptRegions(mirror, document.Bounds);
            if (document.Selection != null) document.Selection = SelectionMask.Remap(document.Selection, document.Width, document.Height, mirror);
            foreach (var key in document.AlphaChannels.Keys.ToArray()) document.AlphaChannels[key] = SelectionMask.Remap(document.AlphaChannels[key], document.Width, document.Height, mirror) ?? Pixels.NewMask(document.Width, document.Height);
            for (var i = 0; i < document.Guides.Count; i++) document.Guides[i] = document.Guides[i].Mirrored(horizontally, (horizontally ? document.Width : document.Height) / 2.0);
        });
        InvalidateAll();
        LayersChanged?.Invoke();
        SelectionChanged?.Invoke();
    }

    /// <summary>Turns the whole document a quarter turn. Layers keep their pixels; only their placement changes.</summary>
    public void RotateCanvas(bool clockwise)
    {
        int width = document.Width, height = document.Height;
        Apply(clockwise ? "Rotate Canvas 90° Clockwise" : "Rotate Canvas 90° Counterclockwise", () =>
        {
            // Clockwise: (x, y) → (height - y, x). Counterclockwise: (x, y) → (y, width - x).
            var turn = clockwise ? new SKMatrix(0, -1, height, 1, 0, 0, 0, 0, 1) : new SKMatrix(0, 1, 0, -1, 0, width, 0, 0, 1);
            foreach (var layer in document.AllLayers())
            {
                var maskPlacement = layer.MaskMatrix;
                if (layer.HasPixels)
                {
                    var t = layer.Transform;
                    var center = turn.MapPoint(t.Center);
                    var rotation = t.Rotation + (clockwise ? 90 : -90);
                    if (rotation > 180) rotation -= 360;
                    if (rotation <= -180) rotation += 360;
                    layer.Transform = t with { X = center.X - t.Width / 2, Y = center.Y - t.Height / 2, Rotation = rotation };
                }
                else if (layer.Mask != null && layer.MaskTransform == null) layer.Mask = RemapDocumentMask(layer.Mask, height, width, turn, 255);
                if (layer.MaskTransform != null && (!layer.MaskLinked || !layer.HasPixels)) layer.PlaceMask(maskPlacement.PostConcat(turn));
            }
            MapPromptRegions(turn, SKRectI.Create(height, width));
            if (document.Selection != null) document.Selection = SelectionMask.Remap(document.Selection, height, width, turn);
            foreach (var key in document.AlphaChannels.Keys.ToArray()) document.AlphaChannels[key] = SelectionMask.Remap(document.AlphaChannels[key], height, width, turn) ?? Pixels.NewMask(height, width);
            for (var i = 0; i < document.Guides.Count; i++) document.Guides[i] = document.Guides[i].Turned(clockwise, width, height);
            document.Width = height;
            document.Height = width;
        });
        composite = null;
        InvalidateAll();
        LayersChanged?.Invoke();
        SelectionChanged?.Invoke();
    }

    /// <summary>Turns the selected layers in place, each around its own center.</summary>
    public void RotateLayers(double degrees)
    {
        if (IndependentMaskTarget is { } maskLayer)
        {
            var t = EditingControlTransform(maskLayer); SetMaskTransform(maskLayer, t with { Rotation = (t.Rotation + degrees) % 360 }); return;
        }
        var layers = SelectedRoots().SelectMany(r => Document.Flatten([r])).Where(l => l.HasPixels && !PositionLocked(l)).ToList();
        if (layers.Count == 0) return;
        Apply("Rotate Layer", () =>
        {
            foreach (var layer in layers)
            {
                var rotation = (layer.Transform.Rotation + degrees) % 360;
                if (rotation > 180) rotation -= 360;
                if (rotation <= -180) rotation += 360;
                layer.Transform = layer.Transform with { Rotation = rotation };
            }
        });
        InvalidateAll();
        LayersChanged?.Invoke();
    }

    /// <summary>Flips the selected layers in place, each around its own center.</summary>
    public void FlipLayers(bool horizontally)
    {
        if (IndependentMaskTarget is { } maskLayer)
        {
            var t = EditingControlTransform(maskLayer);
            SetMaskTransform(maskLayer, Mirror(t, horizontally, horizontally ? 2 * t.X + t.Width : 2 * t.Y + t.Height)); return;
        }
        var layers = SelectedRoots().SelectMany(r => Document.Flatten([r])).Where(l => l.HasPixels && !PositionLocked(l)).ToList();
        if (layers.Count == 0) return;
        Apply(horizontally ? "Flip Layer Horizontal" : "Flip Layer Vertical", () =>
        {
            foreach (var layer in layers)
            {
                var t = layer.Transform;
                var extent = horizontally ? 2 * t.X + t.Width : 2 * t.Y + t.Height;
                layer.Transform = Mirror(t, horizontally, extent);
            }
        });
        InvalidateAll();
    }

    /// <summary>Reflects a transform across the vertical (or horizontal) line in the middle of 0…extent.</summary>
    private static LayerTransform Mirror(LayerTransform t, bool horizontally, double extent)
    {
        float[]? distort = null;
        if (t.Distort is { Length: 8 } d)
            distort = horizontally
                ? [-d[2], d[3], -d[0], d[1], -d[6], d[7], -d[4], d[5]]
                : [d[6], -d[7], d[4], -d[5], d[2], -d[3], d[0], -d[1]];
        return horizontally
            ? t with { X = extent - t.X - t.Width, FlipHorizontal = !t.FlipHorizontal, Rotation = -t.Rotation, Distort = distort }
            : t with { Y = extent - t.Y - t.Height, FlipVertical = !t.FlipVertical, Rotation = -t.Rotation, Distort = distort };
    }
}
