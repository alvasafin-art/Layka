using Layka.Model;
using SkiaSharp;

namespace Layka.Editing;

public sealed partial class EditorSession
{
    /// <summary>Adopts a freshly decoded SVG. Position its viewport, including transparent margins, as one undo step.</summary>
    public Layer PlaceSvg(Document artwork, string name, SKPoint? center = null, SvgSource? generated = null)
    {
        FinishText();
        var group = generated != null || artwork.Layers.Count > 1;
        if (artwork.Layers.Count == 0 || document.AllLayers().Count() + artwork.AllLayers().Count()
            + (group ? 1 : 0) > MaxLayers)
            throw new InvalidDataException("The SVG is empty or exceeds the document layer limit.");
        if (document.RasterPixels() + artwork.RasterPixels() > DocumentLimits.DocumentPixelBudget)
            throw new InvalidDataException("The SVG exceeds the document memory limit.");
        if (!artwork.Profile.Equals(document.Profile))
        {
            var conversion = new EditorSession(artwork);
            conversion.ConvertColorProfile(document.Profile, flatten: false);
            foreach (var layer in artwork.AllLayers()) layer.CachedPixels?.Dispose();
            artwork = conversion.Document;
        }
        var point = center ?? new SKPoint(document.Width / 2f, document.Height / 2f);
        var dx = Math.Round(point.X - artwork.Width / 2d);
        var dy = Math.Round(point.Y - artwork.Height / 2d);
        foreach (var layer in artwork.AllLayers())
            if (layer.HasPixels) layer.TranslateContent(dx, dy);
        var root = group ? Layer.Group(name) : artwork.Layers[0];
        if (group)
        {
            root.Children.AddRange(artwork.Layers);
            if (artwork.Layers[0].ArtworkSource is { } svg && artwork.Layers.All(l => l.ArtworkSource == svg))
                root.ArtworkSource = svg;
        }
        else root.Name = name;
        if (generated != null)
        {
            root.ArtworkSource = generated;
            root.Tags.Add("ai-generated");
        }
        Apply(generated == null ? "Import SVG" : "AI Generate editable SVG", () =>
        {
            if (generated != null) document.SetActive(null);
            document.InsertAboveActive(root);
        });
        EditingMask = false;
        InvalidateAll();
        LayersChanged?.Invoke();
        return root;
    }
}
