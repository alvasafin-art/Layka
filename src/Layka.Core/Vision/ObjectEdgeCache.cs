using Layka.Editing;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Vision;

/// <summary>One exact edge solve. A different click can yield the same silhouette.
/// Keep snapshots private and bounded, never a document or a borrowed bitmap.</summary>
internal sealed class ObjectEdgeCache
{
    private const int MaxPixels = 2 * 1024 * 1024;
    private readonly record struct ModelState(string Path, DateTime Updated, bool PreferGpu, string? Device);
    private static ModelState CurrentModel()
    {
        var path = LocalSelectionModels.Matting.Path;
        return new(path, File.GetLastWriteTimeUtc(path), LocalSelectionRuntime.PreferNativeGpu, LocalSelectionRuntime.MattingDevice);
    }

    private sealed record Entry(int Width, int Height, ObjectSelectionProfile Profile, ModelState Model,
        byte[] Image, byte[] Prior, byte[] Alpha);
    private Entry? last;

    internal SKBitmap GetOrCompute(SKBitmap image, SKBitmap prior, ObjectSelectionProfile profile,
        Func<SKBitmap> compute, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Pixels.IsSrgb8(image) || (long)image.Width * image.Height > MaxPixels)
            return compute();

        var model = CurrentModel();
        var cached = Volatile.Read(ref last);
        if (cached != null && cached.Profile == profile && cached.Model == model &&
            cached.Width == image.Width && cached.Height == image.Height &&
            Matches(prior, cached.Prior) && Matches(image, cached.Image))
        {
            token.ThrowIfCancellationRequested();
            var mask = Pixels.NewMask(image.Width, image.Height);
            cached.Alpha.CopyTo(mask.GetPixelSpan());
            return mask;
        }

        var result = compute();
        try
        {
            token.ThrowIfCancellationRequested();
            // DirectML selects the actual adapter on its first successful run.
            var actual = CurrentModel();
            if (model == actual || model.Device == null && (model with { Device = actual.Device }) == actual)
                Volatile.Write(ref last, new Entry(image.Width, image.Height, profile, actual,
                    Snapshot(image), Snapshot(prior), result.GetPixelSpan().ToArray()));
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    internal void Clear() => Volatile.Write(ref last, null);

    private static bool Matches(SKBitmap bitmap, byte[] bytes)
    {
        var data = bitmap.GetPixelSpan();
        var width = bitmap.Width * bitmap.BytesPerPixel;
        for (var y = 0; y < bitmap.Height; y++)
            if (!data.Slice(y * bitmap.RowBytes, width).SequenceEqual(bytes.AsSpan(y * width, width))) return false;
        return true;
    }

    private static byte[] Snapshot(SKBitmap bitmap)
    {
        var data = bitmap.GetPixelSpan();
        var width = bitmap.Width * bitmap.BytesPerPixel;
        var bytes = new byte[width * bitmap.Height];
        for (var y = 0; y < bitmap.Height; y++)
            data.Slice(y * bitmap.RowBytes, width).CopyTo(bytes.AsSpan(y * width, width));
        return bytes;
    }
}
