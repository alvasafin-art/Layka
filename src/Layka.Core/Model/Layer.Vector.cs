using Layka.ColorManagement;
using Layka.Rendering;
using Layka.Text;
using SkiaSharp;

namespace Layka.Model;

/// <summary>Immutable live artwork in layer-local coordinates. The local frame exists even when
/// no pixel surface has ever been created. History shares the source and any requested preview.</summary>
internal sealed class VectorSource
{
    public SKSizeI Size { get; }
    public ShapeStyle? Shape { get; }
    public TextStyle? Text { get; }
    public ColorDepth Depth { get; }
    public RgbProfile Profile { get; }

    private readonly Lazy<SKBitmap> preview;
    private readonly Lazy<SKBitmap> thumbnail;
    internal SKBitmap Thumbnail => thumbnail.Value;
    internal SKBitmap? Cached => preview.IsValueCreated ? preview.Value : null;
    internal SKBitmap Preview => preview.Value;

    internal VectorSource(SKSizeI size, ShapeStyle? shape, TextStyle? text, ColorDepth depth, RgbProfile profile, SKBitmap? cached = null)
    {
        if ((shape == null) == (text == null) || !DocumentLimits.FitsSurface(size.Width, size.Height, depth == ColorDepth.Sixteen ? 16 : 4))
            throw new InvalidDataException("Invalid vector source or local frame.");
        (Size, Shape, Text, Depth, Profile) = (size, shape, text, depth, profile);
        preview = new(() => cached ?? (Shape != null
            ? VectorRenderer.RenderShape(Shape, Size.Width, Size.Height, Depth, Profile)
            : new TextLayout(Text!).Render(Depth, Profile)));
        if (cached != null) _ = preview.Value;
        thumbnail = new(() => VectorRenderer.Thumbnail(this));
    }
}

public sealed partial class Layer
{
    private LayerKind kind;
    private SKBitmap? raster;
    private ShapeStyle? legacyShape;
    private TextStyle? legacyText;
    private VectorSource? vector;

    public LayerKind Kind
    {
        get => vector != null ? LayerKind.Vector : kind;
        init => kind = value == LayerKind.Vector ? LayerKind.Raster : value;
    }

    public bool IsVector => vector != null;
    internal VectorSource? Vector => vector;
    public SKSizeI SourceSize => vector?.Size ?? raster?.Info.Size ?? SKSizeI.Empty;
    /// <summary>Bounded layer-panel source. Never forces a full-size vector preview.</summary>
    public SKBitmap? ThumbnailSource => vector?.Thumbnail ?? raster;
    internal SKBitmap? CachedPixels => vector?.Cached ?? raster;

    // Compatibility boundary for pixel editing, thumbnails, effects and bitmap interchange.
    // Geometry, rendering and project IO use SourceSize and the live styles directly.
    public SKBitmap? Pixels
    {
        get => vector?.Preview ?? raster;
        set
        {
            if (vector is not { } v) { raster = value; return; }
            if (ReferenceEquals(value, v.Cached) && value != null) return;
            // A replacement preview cannot silently redefine the model's coordinate space.
            if (value != null && value.Info.Size != v.Size)
                throw new InvalidOperationException("Resize the vector frame before replacing its preview.");
            vector = new(v.Size, v.Shape, v.Text, v.Depth, v.Profile, value);
        }
    }

    public ShapeStyle? Shape
    {
        get => vector?.Shape ?? legacyShape;
        set
        {
            if (vector == null) { legacyShape = value; return; }
            if (ReferenceEquals(value, vector.Shape)) return;
            if (value == null) DetachVector();
            else SetVector(vector.Size, value, null, vector.Depth, vector.Profile);
        }
    }

    public TextStyle? Text
    {
        get => vector?.Text ?? legacyText;
        set
        {
            if (vector == null) { legacyText = value; return; }
            if (ReferenceEquals(value, vector.Text)) return;
            if (value == null) DetachVector();
            else SetVector(vector.Size, null, value, vector.Depth, vector.Profile);
        }
    }

    private void DetachVector() => SetRasterSource(vector!.Preview);

    internal void SetRasterSource(SKBitmap? pixels)
    {
        raster = pixels;
        vector = null;
        legacyShape = null;
        legacyText = null;
        SvgVector = false;
    }

    internal void SetVector(SKSizeI frame, ShapeStyle? shape, TextStyle? text, ColorDepth depth, RgbProfile profile, SKBitmap? preview = null)
    {
        vector = new(frame, shape, text, depth, profile, preview);
        raster = null;
        legacyShape = null;
        legacyText = null;
    }

    internal static Layer Artwork(string name, SKSizeI frame, ShapeStyle? shape = null, TextStyle? text = null,
        ColorDepth depth = ColorDepth.Eight, RgbProfile? profile = null, double x = 0, double y = 0)
    {
        var layer = new Layer { Name = name, Transform = LayerTransform.Identity(frame.Width, frame.Height) with { X = x, Y = y } };
        layer.SetVector(frame, shape, text, depth, profile ?? RgbProfile.Srgb);
        return layer;
    }
}
