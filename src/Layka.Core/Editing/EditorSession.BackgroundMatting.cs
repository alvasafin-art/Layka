using System.Runtime.CompilerServices;
using Layka.Rendering;
using Layka.Vision;
using SkiaSharp;

namespace Layka.Editing;

public sealed partial class EditorSession
{
    // Undo restores the exact pixel plane. Key by that plane, and let history own
    // the original. Retain only the model grid and the original selection in layer space.
    private sealed record Cutout(Guid Layer, long BeforeId, WeakReference<SKBitmap> Source, SKBitmap Grid, SKBitmap? Region);
    private readonly ConditionalWeakTable<SKBitmap, Cutout> cutouts = new();

    public bool CanRefineCutout => CanRemoveBackground && ActiveLayer is { Pixels: { } pixels } layer &&
        cutouts.TryGetValue(pixels, out var cutout) && cutout.Layer == layer.Id && cutout.Source.TryGetTarget(out _);

    // A different edit may leave the cutout pixels intact. Never undo that edit from the cutout bar.
    public bool CanCancelBackgroundRemoval => CanUndo && CanRefineCutout &&
        cutouts.TryGetValue(ActiveLayer!.Pixels!, out var cutout) && History.PreviousId == cutout.BeforeId;

    public async Task<bool> RefineCutoutAsync(CancellationToken cancellation = default, Func<bool>? canApply = null)
    {
        if (!CanRefineCutout || ActiveLayer is not { Pixels: { } pixels } layer ||
            !cutouts.TryGetValue(pixels, out var cutout) || !cutout.Source.TryGetTarget(out var source)) return false;
        if (!TrimapMatting.IsAvailable)
            throw new InvalidOperationException("Install BiRefNet V1 Lite Matting for precise edges in AI Settings → Models.");
        var revision = Revision;
        var history = History.CurrentId;
        using var refined = await Task.Run(() =>
        {
            using var matte = BackgroundMatting.Refine(source, cutout.Grid, cancellation);
            return ApplyCutoutMatte(source, matte, cutout.Region, cancellation);
        }, cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (Revision != revision || History.CurrentId != history || ActiveLayer != layer ||
            layer.Pixels != pixels || !CanRefineCutout || canApply?.Invoke() == false) return false;
        if (!BeginPreview("Refine cutout edges")) return false;
        try
        {
            Preview(_ => (Pixels.Clone(refined), 0, 0), mix: false);
            CommitPreview();
            return true;
        }
        catch { CancelPreview(); throw; }
    }

    internal static SKBitmap ApplyCutoutMatte(SKBitmap source, SKBitmap matte, SKBitmap? region, CancellationToken token)
    {
        // Recompose once from the uncut layer, even if the current selection changed.
        var result = ApplyForegroundAlpha(source, matte);
        try { return MixBySelection(source, result, region, token); }
        catch { result.Dispose(); throw; }
    }
}
