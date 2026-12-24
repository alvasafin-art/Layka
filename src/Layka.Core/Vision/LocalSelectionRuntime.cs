using Layka.Rendering;
using SkiaSharp;

namespace Layka.Vision;

/// <summary>Local, offline object selection and edge matting.</summary>
public static class LocalSelectionRuntime
{
    private static readonly SemaphoreSlim mattingGate = new(1, 1);
    private static readonly SemaphoreSlim selectionGate = new(1, 1);
    private static ImageEmbedding? lastImage;

    // The optional Linux GPU worker still uses Python. These models use native ONNX Runtime instead.
    internal static bool PreferNativeGpu => OperatingSystem.IsWindows() && ModelRunner.PreferGpu;

    public static string? MattingDevice => CanMatte ? ModelRunner.DeviceFor(LocalSelectionModels.Matting, PreferNativeGpu) : null;
    public static bool SelectionRuntimeAvailable => ModelRunner.IsAvailable;
    public static bool CanSelect => LocalSelectionModels.Selection.All(ModelRunner.CanRun);
    public static bool CanMatte => ModelRunner.CanRun(LocalSelectionModels.Matting);
    public static string? SelectionDevice => CanSelect ? ModelRunner.DeviceFor(PromptModels.MobileSam.Encoder, PreferNativeGpu) : null;
    public static string? DetailDevice => ModelRunner.CanRun(LocalSelectionModels.Detail)
        ? ModelRunner.DeviceFor(LocalSelectionModels.Detail, PreferNativeGpu) : null;

    internal static void RequireSelection()
    {
        if (!CanSelect)
            throw new InvalidOperationException("Install MobileSAM INT8 and ViTMatte Small D646 in AI Settings → Models.");
    }

    internal static SKBitmap Segment(SKBitmap source, SKPointI? point, SKRectI? box, CancellationToken cancellation)
    {
        RequireSelection();
        selectionGate.Wait(cancellation);
        try
        {
            var model = PromptModels.MobileSam;
            using var display = Pixels.IsSrgb8(source) ? null : Pixels.DisplayCopy(source);
            var image = display ?? source;
            var embedding = PromptSegmentation.Encode(image, model, lastImage, cancellation);
            lastImage = embedding;
            return PromptSegmentation.Decode(embedding, model, image.Width, image.Height,
                point is { } hit ? new SKPoint(hit.X, hit.Y) : null, box, cancellation);
        }
        finally { selectionGate.Release(); }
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
        Interlocked.Exchange(ref lastImage, null);
        ObjectEdgeRefinement.ClearCache();
    }
}
