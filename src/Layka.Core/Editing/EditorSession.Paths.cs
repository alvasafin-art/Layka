using Layka.Model;
using Layka.Rendering;
using Layka.Selections;
using SkiaSharp;
namespace Layka.Editing;

public sealed partial class EditorSession
{
    public Layer AddPath(VectorPath documentPath)
    {
        documentPath = documentPath.Normalized();
        if (documentPath.Nodes.Length < 2) throw new ArgumentException("A path needs at least two finite nodes.");
        var nodes = documentPath.Nodes;
        var left = Math.Floor(nodes.Min(n => Math.Min(n.X, Math.Min(n.InX, n.OutX))) - 2);
        var top = Math.Floor(nodes.Min(n => Math.Min(n.Y, Math.Min(n.InY, n.OutY))) - 2);
        var width = Math.Max(2, (int)Math.Ceiling(nodes.Max(n => Math.Max(n.X, Math.Max(n.InX, n.OutX))) - left + 2));
        var height = Math.Max(2, (int)Math.Ceiling(nodes.Max(n => Math.Max(n.Y, Math.Max(n.InY, n.OutY))) - top + 2));
        if (!DocumentLimits.FitsSurface(width, height)) throw new InvalidOperationException("The path exceeds the surface size limit.");
        var local = RemapVectorGrid(documentPath, 1, 1, (int)left, (int)top, width, height);
        var style = new ShapeStyle(ShapeKind.Path, (uint)Foreground, 0) { Path = local, FillEnabled = documentPath.Closed, Stroke = (uint)Foreground, StrokeWidth = 2 };
        var layer = Layer.Artwork(document.UniqueName("Path"), new(width, height), shape: style,
            depth: document.WorkingDepth, profile: document.Profile, x: left, y: top);
        Apply("New Path", () => document.InsertAboveActive(layer)); InvalidateAll(); LayersChanged?.Invoke(); return layer;
    }
    public void ConvertShapeToPath(Layer layer)
    {
        if (layer.Shape is not {} style || style.Kind == ShapeKind.Path || !layer.HasPixels || PixelsLocked(layer)) return;
        ChangeShapeStyle(layer, WithEditedPath(style, VectorRenderer.ShapeOutline(style, layer.SourceSize)));
    }

    /// <summary>The outline in layer-local coordinates, including live shapes before their first point edit.</summary>
    public static VectorPath? EditableShapePath(Layer layer) =>
        layer.Shape is { } style && layer.HasPixels
            ? style.Kind == ShapeKind.Path ? style.Path : VectorRenderer.ShapeOutline(style, layer.SourceSize)
            : null;


    private static ShapeStyle WithEditedPath(ShapeStyle style, VectorPath path)
    {
        var converted=style with { Kind=ShapeKind.Path,Path=path,ContourMargin=null };
        if (!path.Closed && style.Kind != ShapeKind.Line && (style.Kind != ShapeKind.Path || style.Path?.Closed == true))
            converted = converted with { FillEnabled = false };
        if(style.Kind==ShapeKind.Line) converted=converted with { FillEnabled=false, Stroke=style.Fill, StrokeGradient=style.FillGradient,
            FillGradient=null, StrokeWidth=style.LineWidth, StrokeEnabled=style.StrokeEnabled, RoundCaps=true };
        return converted;
    }

    public static VectorPath? EditableTextCurve(Layer layer)
    {
        if (layer.Text is not { Path: { } path } style || !layer.HasPixels) return null;
        var pixels = layer.SourceSize;
        var origin = Text.TextLayout.PathOriginFor(style);
        return path.MapOutline(1.0 / pixels.Width, 1.0 / pixels.Height, -origin.X / pixels.Width, -origin.Y / pixels.Height);
    }

    public void PreviewTextCurve(Layer layer, VectorPath outline)
    {
        if (!IsInteracting || layer.Text is not { Path: { } path } style || PixelsLocked(layer)) return;
        var next = path with { Outline = outline };
        if (!next.IsValid() || next == path) return;
        var layout = new Text.TextLayout(style with { Path = next });
        if (!DocumentLimits.FitsSurface(layout.Width, layout.Height, document.WorkingDepth == ColorDepth.Sixteen ? 16 : 4)) return;
        SetText(layer, layout.Style);
        TextChanged?.Invoke();
    }

    public void PreviewVectorPath(Layer layer, VectorPath path, bool mask, bool fitToPath = false)
    {
        if (!IsInteracting || PixelsLocked(layer) || !layer.HasPixels) return;
        if (mask) { if (layer.VectorMask == null) layer.VectorMaskFollowsWarp = !layer.HasWarp; layer.VectorMask = path; }
        else if (fitToPath && PendingCanvas?.Find(layer.Id) is { Shape: { } initial } basis)
        {
            var before = AffectedArea(layer);
            // The pointer supplies nodes in the grid at mouse-down. Grow that grid afresh each frame.
            if (FitEditedPath(layer, basis, WithEditedPath(initial, path)))
                Invalidate(Geometry.Union(before, AffectedArea(layer)));
            return;
        }
        else if (layer.Shape is { } style)
            UpdateShapeSource(layer, WithEditedPath(style, path), layer.SourceSize.Width, layer.SourceSize.Height);
        InvalidateAll(); LayersChanged?.Invoke();
    }
    public void CompletePathEdit(Layer layer)
    {
        if (layer.Shape is not { Path.Nodes.Length: >= 2 } style || !layer.HasPixels || PixelsLocked(layer)) return;
        if (FitEditedPath(layer, layer, style)) { InvalidateAll(); LayersChanged?.Invoke(); }
    }

    public void CommitPathPreview()
    {
        Commit();
        LayersChanged?.Invoke();
    }

    private bool FitEditedPath(Layer layer, Layer basis, ShapeStyle style)
    {
        var isPreview = !ReferenceEquals(layer, basis);
        var old = basis.SourceSize;
        var geometry = style.Path!;
        using var outline = geometry.Build(old.Width, old.Height);
        var bounds = outline.TightBounds;
        if (outline.IsEmpty && !isPreview) return false;
        var pad = style.Stroke == null ? 0 : style.StrokeWidth / 2;
        if (style.StrokeOptions != null)
        {
            var ink = VectorStrokeGeometry.InkBounds(style, old.Width, old.Height);
            if (!ink.IsEmpty) bounds.Union(ink);
            pad = 0;
        }
        int left=Math.Min(0,(int)Math.Floor(bounds.Left-pad)), top=Math.Min(0,(int)Math.Floor(bounds.Top-pad));
        int right=Math.Max(old.Width,(int)Math.Ceiling(bounds.Right+pad)), bottom=Math.Max(old.Height,(int)Math.Ceiling(bounds.Bottom+pad));
        var w=right-left; var h=bottom-top;
        var grows = left != 0 || top != 0 || w != old.Width || h != old.Height;
        if (!grows && !isPreview) return false;
        if (!DocumentLimits.FitsSurface(w, h, document.WorkingDepth == ColorDepth.Sixteen ? 16 : 4))
        {
            if (isPreview) return false;
            throw new InvalidOperationException("The edited path exceeds the surface size limit.");
        }
        VectorPath Remap(VectorPath path) => RemapVectorGrid(path, old.Width, old.Height, left, top, w, h);
        var placement = grows && basis.Mask != null ? basis.MaskMatrix : (SKMatrix?)null;
        var transform = grows
            ? LayerTransform.FromMatrix(SKMatrix.CreateTranslation(left, top).PostConcat(basis.Matrix), w, h)
            : basis.Transform;
        var next = grows ? style with { Path = Remap(geometry) } : style;
        UpdateShapeSource(layer, next, w, h);
        layer.VectorMask = grows && basis.VectorMask is { } vectorMask ? Remap(vectorMask) : basis.VectorMask;
        layer.Transform = transform;
        layer.MaskTransform = basis.MaskTransform;
        if (placement is { } maskPlacement) layer.PlaceMask(maskPlacement);
        return true;
    }
    private static VectorPath RemapVectorGrid(VectorPath path, int oldWidth, int oldHeight, int left, int top, int width, int height) =>
        path with { Nodes = path.Nodes.Select(n => n with { X = (n.X * oldWidth - left) / width, Y = (n.Y * oldHeight - top) / height,
            InX = (n.InX * oldWidth - left) / width, InY = (n.InY * oldHeight - top) / height,
            OutX = (n.OutX * oldWidth - left) / width, OutY = (n.OutY * oldHeight - top) / height }).ToArray() };

    public void PathToSelection(Layer layer)
    {
        var geometry = layer.VectorMask ?? EditableShapePath(layer);
        if (geometry == null || !layer.HasPixels) return;
        using var path = geometry.Build(layer.SourceSize.Width, layer.SourceSize.Height); path.Transform(layer.Matrix);
        using var mask = SelectionMask.FromPath(document.Width, document.Height, path); Select(mask, SelectionMode.Replace, "Path to Selection");
    }
    public void ApplyPathAsVectorMask(Layer source, Layer target)
    {
        var geometry = EditableShapePath(source);
        if (geometry == null || !geometry.IsFullyClosed || !source.HasPixels || !target.HasPixels || PixelsLocked(target) || !target.Matrix.TryInvert(out var inverse)) return;
        var matrix = SKMatrix.Concat(inverse, source.Matrix);
        BezierNode Convert(BezierNode n)
        {
            var anchor = matrix.MapPoint((float)n.X * source.SourceSize.Width, (float)n.Y * source.SourceSize.Height);
            var incoming = matrix.MapPoint((float)n.InX * source.SourceSize.Width, (float)n.InY * source.SourceSize.Height);
            var outgoing = matrix.MapPoint((float)n.OutX * source.SourceSize.Width, (float)n.OutY * source.SourceSize.Height);
            return new(anchor.X / target.SourceSize.Width, anchor.Y / target.SourceSize.Height, incoming.X / target.SourceSize.Width, incoming.Y / target.SourceSize.Height, outgoing.X / target.SourceSize.Width, outgoing.Y / target.SourceSize.Height) { StartsContour = n.StartsContour, StartsUnion = n.StartsUnion };
        }
        Apply("Vector Mask", () => { target.VectorMask = geometry with { Nodes = geometry.Nodes.Select(Convert).ToArray() }; target.VectorMaskEnabled = true; target.VectorMaskFollowsWarp = !target.HasWarp; }); InvalidateAll(); LayersChanged?.Invoke();
    }
    public void RemoveVectorMask(Layer layer)
    {
        if (layer.VectorMask == null || PixelsLocked(layer)) return;
        Apply("Delete Vector Mask", () => layer.VectorMask = null); InvalidateAll(); LayersChanged?.Invoke();
    }
    public bool RefinedSelectionToMask(SKBitmap selection)
    {
        if (ActiveLayer is not { Pixels: { } pixels } layer || PixelsLocked(layer) || !layer.Matrix.TryInvert(out var inverse)) return false;
        var mask = SelectionMask.Remap(selection, pixels.Width, pixels.Height, inverse) ?? Pixels.NewMask(pixels.Width, pixels.Height);
        var candidate = document.Clone(); candidate.Find(layer.Id)!.Mask = mask;
        if (candidate.RasterPixels() > DocumentLimits.DocumentPixelBudget) { mask.Dispose(); throw new InvalidOperationException("The refined mask exceeds the document raster memory budget."); }
        var hadSelection = document.Selection != null;
        Apply("Refine Layer Mask", () =>
        {
            layer.Mask = mask;
            layer.MaskEnabled = true; layer.MaskLinked = true; layer.MaskFollowsWarp = !layer.HasWarp;
            layer.MaskTransform = null; layer.MaskDefault = 0; layer.MaskDensity = 1; layer.MaskFeather = 0;
            document.Selection = null;
        });
        EditingMask = true;
        InvalidateAll();
        LayersChanged?.Invoke();
        if (hadSelection) SelectionChanged?.Invoke();
        return true;
    }
}
