using Layka.Rendering;
using SkiaSharp;

namespace Layka.Vision;

/// <summary>Local, offline object selection and edge matting.</summary>
public static class LocalSelectionRuntime
{
    private static readonly SemaphoreSlim mattingGate = new(1, 1);
    // Each native handle owns one active image. Never share a handle across
    // concurrent calls or let a moving crop evict the document image.
    private static readonly Worker document = new(), detail = new();
    // Two simultaneous encoders need several hundred additional MiB.
    internal static bool CanOverlap { get; } = Environment.ProcessorCount >= 4 &&
        GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >= 8L * 1024 * 1024 * 1024;

    private sealed class Worker
    {
        private readonly SemaphoreSlim gate = new(1, 1);
        private MediaPipeSelection? segmenter;
        private (string Path, long Length, DateTime Updated) loadedModel;

        internal SKBitmap Predict(SKBitmap input, int width, int height, SKPointI? point, SKRectI? box, CancellationToken token)
        {
            gate.Wait(token);
            try
            {
                var file = RequireMagicTouch();
                var stamp = (file.FullName, file.Length, file.LastWriteTimeUtc);
                if (segmenter == null || loadedModel != stamp)
                {
                    if (!LocalSelectionModels.MagicTouch.Verify())
                        throw new InvalidDataException("MagicTouch V2 INT8 failed its checksum. Reinstall it in AI Settings → Models.");
                    token.ThrowIfCancellationRequested();
                    var replacement = new MediaPipeSelection(file.FullName);
                    segmenter?.Dispose();
                    segmenter = replacement;
                    loadedModel = stamp;
                }
                return segmenter.Segment(input, width, height, point, box, token);
            }
            finally { gate.Release(); }
        }

        internal void Release()
        {
            gate.Wait();
            try { segmenter?.Dispose(); segmenter = null; }
            finally { gate.Release(); }
        }
    }

    // The optional Linux GPU worker still uses Python. These models use native ONNX Runtime instead.
    internal static bool PreferNativeGpu => OperatingSystem.IsWindows() && ModelRunner.PreferGpu;

    public static string? MattingDevice => CanMatte ? ModelRunner.DeviceFor(LocalSelectionModels.Matting, PreferNativeGpu) : null;
    public static bool SelectionRuntimeAvailable => MediaPipeSelection.IsAvailable;
    public static bool CanSelect => SelectionRuntimeAvailable && LocalSelectionModels.MagicTouch.IsInstalled;
    public static bool CanMatte => ModelRunner.CanRun(LocalSelectionModels.Matting);

    internal static FileInfo RequireMagicTouch()
    {
        if (!MediaPipeSelection.IsAvailable)
            throw new InvalidOperationException("The MediaPipe library is missing or could not load.");
        var file = new FileInfo(LocalSelectionModels.MagicTouch.Path);
        if (!file.Exists || file.Length != LocalSelectionModels.MagicTouch.Bytes)
            throw new InvalidOperationException("Install MagicTouch V2 INT8 in AI Settings → Models.");
        return file;
    }

    internal static SKBitmap Segment(SKBitmap source, SKPointI? point, SKRectI? box, CancellationToken cancellation, bool crop = false)
    {
        var scale = Math.Min(1.0, 1200.0 / Math.Max(source.Width, source.Height));
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        using var display = Pixels.IsSrgb8(source) ? null : Pixels.DisplayCopy(source);
        using var input = width == source.Width && height == source.Height ? null : Pixels.NewColor(width, height);
        if (input != null)
        {
            using var canvas = new SKCanvas(input);
            canvas.DrawImage(Pixels.ImageOf(display ?? source), SKRect.Create(width, height), new SKSamplingOptions(SKFilterMode.Linear));
        }

        // Normalize against the original bounds so resizing cannot move the prompt.
        var modelInput = input ?? display ?? source;
        var worker = crop && CanOverlap ? detail : document;
        var reduced = worker.Predict(modelInput, source.Width, source.Height, point, box, cancellation);
        if (input == null) return reduced;
        using (reduced)
        {
            var result = Pixels.NewMask(source.Width, source.Height);
            using var canvas = new SKCanvas(result);
            canvas.DrawImage(Pixels.ImageOf(reduced), SKRect.Create(result.Width, result.Height), new SKSamplingOptions(SKFilterMode.Nearest));
            return result;
        }
    }

    internal static SKBitmap Matte(SKBitmap image, CancellationToken cancellation)
    {
        using var grid = MatteGrid(image, cancellation);
        return LocalSelectionGeometry.ScaleForeground(grid, image);
    }

    internal static SKBitmap MatteGrid(SKBitmap image, CancellationToken cancellation)
    {
        mattingGate.Wait(cancellation);
        try { return LocalSelectionGeometry.PredictForegroundGrid(image, LocalSelectionModels.Matting, cancellation); }
        finally { mattingGate.Release(); }
    }

    public static void Shutdown()
    {
        document.Release();
        detail.Release();
        ObjectEdgeRefinement.ClearCache();
    }
}
