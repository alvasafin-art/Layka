using Layka.Rendering;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;
using System.Security.Cryptography;

namespace Layka.Vision;

public sealed record ImageEmbedding(float[] Data, int Width, int Height)
{
    internal bool PreferGpu { get; init; }
    internal byte[]? InputHash { get; init; }
}

/// <summary>Encoder/prompt-decoder pipelines with aspect-correct SAM logit reconstruction.</summary>
public static class PromptSegmentation
{
    internal static SKBitmap Place(SKBitmap mask, SKRectI area, SKRectI canvas)
    {
        if (area == canvas) return Pixels.Clone(mask);
        var result = Pixels.NewMask(canvas.Width, canvas.Height);
        using var draw = new SKCanvas(result);
        draw.DrawBitmap(mask, area.Left, area.Top);
        return result;
    }

    // SAM uses a separable bilinear filter with a widened footprint for
    // reduction and byte rounding between passes (Pillow ResizeLongestSide).
    private static void ResizeMobile(SKBitmap source, SKBitmap target, CancellationToken token)
    {
        const int unit = 1 << 22;
        static (int Start, int[] Weights)[] Kernel(int src, int dst)
        {
            double scale = (double)src / dst, radius = Math.Max(1, scale);
            return Enumerable.Range(0, dst).Select(i =>
            {
                double center = (i + .5) * scale;
                int start = Math.Max(0, (int)(center - radius + .5));
                int end = Math.Min(src, (int)(center + radius + .5));
                var taps = Enumerable.Range(start, end - start)
                    .Select(j => Math.Max(0, 1 - Math.Abs((j + .5 - center) / radius))).ToArray();
                double sum = taps.Sum();
                return (start, taps.Select(t => (int)(unit * t / sum + .5)).ToArray());
            }).ToArray();
        }

        var horizontal = Kernel(source.Width, target.Width);
        var vertical = Kernel(source.Height, target.Height);
        var pixels = new PixelBuffer(source);
        var output = target.GetPixelSpan();
        int stride = target.Width * 3;
        var rows = new byte[vertical.Max(k => k.Weights.Length) * stride];
        int next = 0;
        for (int y = 0; y < target.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            var (top, weights) = vertical[y];
            for (; next < top + weights.Length; next++)
            {
                int row = next * stride % rows.Length;
                for (int x = 0; x < target.Width; x++)
                {
                    var (start, taps) = horizontal[x];
                    int r = unit / 2, g = r, b = r;
                    for (int j = 0; j < taps.Length; j++)
                    {
                        var c = pixels.Read(start + j, next);
                        // Flatten premultiplied samples on white before filtering.
                        int Byte(float v) => (int)MathF.Round(Math.Clamp(v + 1 - c.A, 0, 1) * 255);
                        r += taps[j] * Byte(c.R);
                        g += taps[j] * Byte(c.G);
                        b += taps[j] * Byte(c.B);
                    }
                    rows[row++] = (byte)(r / unit);
                    rows[row++] = (byte)(g / unit);
                    rows[row++] = (byte)(b / unit);
                }
            }
            int dest = y * target.RowBytes;
            for (int x = 0; x < stride; x++)
            {
                int sum = unit / 2;
                for (int j = 0; j < weights.Length; j++)
                    sum += weights[j] * rows[(top + j) * stride % rows.Length + x];
                output[dest++] = (byte)(sum / unit);
                if (x % 3 == 2) output[dest++] = 255;
            }
        }
        Pixels.Invalidate(target);
    }

    public static ImageEmbedding Encode(SKBitmap image, PromptModel model, CancellationToken cancellation = default) =>
        Encode(image, model, null, cancellation);

    internal static ImageEmbedding Encode(SKBitmap image, PromptModel model, ImageEmbedding? previous, CancellationToken cancellation)
    {
        var scale = 1024.0 / Math.Max(image.Width, image.Height);
        var w = Math.Max(1, (int)(image.Width * scale + .5)); var h = Math.Max(1, (int)(image.Height * scale + .5));
        using var resized = Pixels.NewColor(w, h);
        ResizeMobile(image, resized, cancellation);
        cancellation.ThrowIfCancellationRequested();
        // Selection history can change while a sampled composition stays identical.
        // Compare exactly what the encoder sees, including document color conversion.
        var hash = SHA256.HashData(resized.GetPixelSpan());
        var preferGpu = LocalSelectionRuntime.PreferNativeGpu;
        if (previous?.InputHash is { } priorHash && previous.PreferGpu == preferGpu && previous.Width == w && previous.Height == h && hash.AsSpan().SequenceEqual(priorHash))
            return previous;
        var data = new float[w * h * 3];
        var pixels = resized.GetPixelSpan();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                for (int c = 0; c < 3; c++)
                    data[(y * w + x) * 3 + c] = pixels[y * resized.RowBytes + x * 4 + c];
        var tensor = new DenseTensor<float>(data, [h, w, 3]);
        var result = ModelRunner.RunTensors(model.Encoder, [NamedOnnxValue.CreateFromTensor("input_image", tensor)],
            ["image_embeddings"], cancellation, preferGpu)[0];
        if (!result.Dimensions.SequenceEqual(new[] { 1, 256, 64, 64 })) throw new InvalidDataException("Unexpected SAM image embedding dimensions.");
        return new(result.Data, w, h) { InputHash = hash, PreferGpu = preferGpu };
    }

    public static SKBitmap Decode(ImageEmbedding image, PromptModel model, int width, int height,
        SKPoint? point, SKRectI? box, CancellationToken cancellation = default)
    {
        float scaleX = (float)image.Width / width, scaleY = (float)image.Height / height;
        float[] coords = box is { } b ? [b.Left * scaleX, b.Top * scaleY, b.Right * scaleX, b.Bottom * scaleY]
            : [point!.Value.X * scaleX, point.Value.Y * scaleY, 0, 0];
        float[] labels = box != null ? [2, 3] : [1, -1];
        var outputs = ModelRunner.RunTensors(model.Decoder,
        [
            NamedOnnxValue.CreateFromTensor("image_embeddings", new DenseTensor<float>(image.Data, [1, 256, 64, 64])),
            NamedOnnxValue.CreateFromTensor("point_coords", new DenseTensor<float>(coords, [1, 2, 2])),
            NamedOnnxValue.CreateFromTensor("point_labels", new DenseTensor<float>(labels, [1, 2])),
            NamedOnnxValue.CreateFromTensor("mask_input", new DenseTensor<float>(new float[256 * 256], [1, 1, 256, 256])),
            NamedOnnxValue.CreateFromTensor("has_mask_input", new DenseTensor<float>(new float[1], [1]))
        ], ["low_res_masks", "iou_predictions"], cancellation, LocalSelectionRuntime.PreferNativeGpu);
        return Reconstruct(SelectMobileMask(outputs[0], outputs[1]), image.Width, image.Height, width, height, cancellation);
    }

    internal static float[] SelectMobileMask(ModelRunner.Output masks, ModelRunner.Output scores)
    {
        if (masks.Dimensions is not [1, 3, 256, 256] || scores.Dimensions is not [1, 3] ||
            masks.Data.Length != 3 * 256 * 256 || scores.Data.Length != 3 ||
            scores.Data.Any(v => !float.IsFinite(v)) || masks.Data.Any(v => !float.IsFinite(v)))
            throw new InvalidDataException("Invalid MobileSAM predictions.");

        // Match the native argmax, including the first index on an exact tie.
        int best = 0;
        for (int i = 1; i < 3; i++)
            if (scores.Data[i] > scores.Data[best]) best = i;
        return masks.Data.AsSpan(best * 256 * 256, 256 * 256).ToArray();
    }

    internal static SKBitmap Reconstruct(float[] logits, int contentWidth, int contentHeight,
        int width, int height, CancellationToken cancellation = default)
    {
        // Resize logits before thresholding and exclude the bottom/right padding.
        var plane = Resize(logits, 256, 256, 1024, 1024);
        var cropped = new float[contentWidth * contentHeight];
        for (int y = 0; y < contentHeight; y++)
            Array.Copy(plane, y * 1024, cropped, y * contentWidth, contentWidth);
        var result = Pixels.NewMask(width, height);
        try
        {
            var dst = result.GetPixelSpan();
            for (int y = 0; y < height; y++)
            {
                cancellation.ThrowIfCancellationRequested();
                for (int x = 0; x < width; x++)
                    dst[y * result.RowBytes + x] = Sample(cropped, contentWidth, contentHeight, x, y, width, height) > 0
                        ? (byte)255 : (byte)0;
            }
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    private static float[] Resize(float[] source, int sw, int sh, int w, int h)
    {
        if (sw == w && sh == h) return source;
        var result = new float[w * h];
        for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) result[y * w + x] = Sample(source, sw, sh, x, y, w, h);
        return result;
    }

    private static float Sample(float[] source, int sw, int sh, int x, int y, int w, int h)
    {
        var fy = Math.Clamp((y + .5f) * sh / h - .5f, 0, sh - 1); var y0 = (int)fy; var y1 = Math.Min(sh - 1, y0 + 1); var ty = fy - y0;
        var fx = Math.Clamp((x + .5f) * sw / w - .5f, 0, sw - 1); var x0 = (int)fx; var x1 = Math.Min(sw - 1, x0 + 1); var tx = fx - x0;
        return (source[y0 * sw + x0] * (1 - tx) + source[y0 * sw + x1] * tx) * (1 - ty)
            + (source[y1 * sw + x0] * (1 - tx) + source[y1 * sw + x1] * tx) * ty;
    }
}
