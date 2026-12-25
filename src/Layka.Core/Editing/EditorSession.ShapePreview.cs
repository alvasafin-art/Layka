using Layka.Model;

namespace Layka.Editing;

public sealed partial class TransformEdit
{
    // A queued frame owns this version even if another pointer event or Undo arrives.
    internal Lazy<Layer[]>? ShapePreview { get; private set; }

    internal void RefreshScaledStyles()
    {
        if (session.FreeTransform?.Initial != this || session.Transform is not { } edit) return;
        edit.RefreshShapePreview();
        session.InvalidateAll();
    }

    private void RefreshShapePreview()
    {
        ShapePreview = null;
        if (maskTarget != null || IsMovingAutoLayout || session.WarpEdit != null || session.FreeTransform?.WarpChanged == true) return;
        var initial = session.FreeTransform?.Initial ?? this;
        List<(Layer Layer, int Width, int Height)>? shapes = null;
        foreach (var (layer, start) in initial.layers)
        {
            if (layer.Shape == null || layer.Pixels is not { } pixels || layer.HasWarp || !layer.Visible) continue;
            int w = Math.Max(1, (int)Math.Round(layer.Transform.Width)), h = Math.Max(1, (int)Math.Round(layer.Transform.Height));
            if (w == pixels.Width && h == pixels.Height || !DocumentLimits.FitsSurface(w, h, pixels.BytesPerPixel)) continue;
            var copy = layer.Clone();
            if (session.FreeTransform?.ScaleStyles == true) ScaleLiveStyle(copy, start);
            (shapes ??= []).Add((copy, w, h));
        }
        if (shapes != null)
            ShapePreview = EditorSession.CreateShapePreview(shapes, session.Document, Layers.Count == 1 && session.FreeTransform == null);
    }
}

public sealed partial class EditorSession
{
    private Lazy<Layer[]>? capturedShapePreview;

    internal static Lazy<Layer[]> CreateShapePreview(List<(Layer Layer, int Width, int Height)> shapes, Document source, bool snap)
    {
        var depth = source.WorkingDepth;
        var profile = source.Profile;
        // Rasterize on first render, not for every intermediate pointer sample.
        return new(() =>
        {
            const long budget = 32L * 1024 * 1024;
            var bytes = shapes.Sum(s => (long)s.Width * s.Height * s.Layer.Pixels!.BytesPerPixel);
            var scale = Math.Min(1, Math.Sqrt((double)budget / bytes));
            foreach (var (layer, width, height) in shapes)
            {
                var placement = layer.Transform;
                var w = Math.Max(1, (int)Math.Round(width * scale));
                var h = Math.Max(1, (int)Math.Round(height * scale));
                var raster = Layka.Rendering.VectorRenderer.RenderShape(layer.Shape!, width, height, depth, profile, w, h);
                ReplaceLivePixels(layer, raster);
                if (!snap || w != width || h != height) layer.Transform = placement;
            }
            return shapes.Select(s => s.Layer).ToArray();
        });
    }
}
