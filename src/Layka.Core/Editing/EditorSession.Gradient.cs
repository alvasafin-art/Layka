using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Editing;

public sealed partial class EditorSession
{
    public GradientRamp DefaultGradientRamp => GradientRamp ?? ForegroundGradient(GradientToTransparent);

    public GradientRamp ForegroundGradient(bool transparent) => Model.GradientRamp.Between(
        (uint)Foreground, (uint)(transparent ? Foreground.WithAlpha(0) : Background));

    /// <summary>Starts drawing a live gradient above the current layer. The canvas commits the gesture on release.</summary>
    public Layer? BeginGradientLayer(SKPoint from, SKPoint to)
    {
        var width = document.Width;
        var height = document.Height;
        if (!DocumentLimits.FitsSurface(width, height, document.WorkingDepth == ColorDepth.Sixteen ? 16 : 4))
        {
            Problem?.Invoke($"That gradient is too large. A layer can cover up to {DocumentLimits.MaxSurfaceMegapixels} megapixels.");
            return null;
        }
        var style = new ShapeStyle(ShapeKind.Rectangle, 0xFFFFFFFF, 0)
        {
            FillGradient = new VectorGradient(DefaultGradientRamp, GradientRadial) { Endpoints = Endpoints(from, to, width, height) }
        }.Clamped();
        var layer = Layer.Artwork(document.UniqueName("Gradient"), new(width, height), shape: style,
            depth: document.WorkingDepth, profile: document.Profile);
        layer.Opacity = Math.Clamp(GradientOpacity, 0, 1);
        if (document.Selection is { } selection) layer.Mask = Pixels.Clone(selection);
        Begin("Gradient");
        // Preserve the selected layer's parent, even when the selected layer is an expanded group.
        if (ActiveLayer is { IsGroup: true } group && document.SiblingsOf(group.Id) is { } siblings)
        {
            siblings.Insert(siblings.IndexOf(group) + 1, layer);
            document.SetActive(layer.Id);
        }
        else document.InsertAboveActive(layer);
        Invalidate(AffectedArea(layer));
        LayersChanged?.Invoke();
        return layer;
    }

    public void MoveGradientEndpoints(Layer layer, SKPoint from, SKPoint to)
    {
        if (layer.PlacedGradient is not { } gradient || !layer.HasPixels || !layer.Matrix.TryInvert(out var inverse)) return;
        var endpoints = Endpoints(inverse.MapPoint(from), inverse.MapPoint(to), layer.SourceSize.Width, layer.SourceSize.Height);
        ChangeGradientLayer(layer, gradient with { Endpoints = endpoints }, layer.Opacity, preview: true);
    }

    private (Guid LayerId, int Revision)? gradientStyleEdit;

    public void ChangeGradientLayer(Layer layer, VectorGradient gradient, double opacity, bool preview = false, bool merge = false)
    {
        if (layer.PlacedGradient is not { } current || !layer.HasPixels ||
            document.Find(layer.Id) != layer || PixelsLocked(layer) || preview && !IsInteracting) return;
        gradient = gradient.Normalized();
        opacity = Math.Clamp(opacity, 0, 1);
        if (current == gradient && layer.Opacity == opacity) return;
        void Change()
        {
            if (current != gradient)
            {
                var style = layer.Shape! with { FillGradient = gradient };
                var pixels = layer.CachedPixels;
                UpdateShapeSource(layer, style, layer.SourceSize.Width, layer.SourceSize.Height);
                if (preview && !layer.IsVector && pixels != null && !ReferenceEquals(pixels, PendingCanvas?.Find(layer.Id)?.CachedPixels))
                {
                    Pixels.Invalidate(pixels);
                    pixels.Dispose();
                }
            }
            SetOpacity(layer, opacity);
        }
        if (preview) Change();
        else
        {
            Apply("Gradient Properties", Change);
            if (merge && gradientStyleEdit is { } last && last.LayerId == layer.Id && last.Revision == Revision - 1)
                FoldLastStep("Gradient Properties");
            gradientStyleEdit = (layer.Id, Revision);
            LayersChanged?.Invoke();
        }
    }

    private static GradientEndpoints Endpoints(SKPoint from, SKPoint to, int width, int height) =>
        new((double)from.X / width, (double)from.Y / height, (double)to.X / width, (double)to.Y / height);
}
