using System.Security.Cryptography;
using System.Buffers.Binary;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Painting;

/// <summary>Immutable single-channel resource. Build the pyramid once, never on pointer movement.</summary>
public sealed class BrushMask : IEquatable<BrushMask>
{
    private readonly List<Level> levels = [];
    public int Width => levels[0].Width;
    public int Height => levels[0].Height;
    public string Id { get; }
    public ReadOnlyMemory<byte> Samples => levels[0].Data;

    public BrushMask(int width, int height, byte[] samples) : this(width, height, samples.AsMemory()) { }

    [System.Text.Json.Serialization.JsonConstructor]
    private BrushMask(int width, int height, ReadOnlyMemory<byte> samples)
    {
        CheckSize(width, height);
        if (samples.Length != width * height) throw new InvalidDataException("Invalid brush dimensions.");
        var data = samples.ToArray();
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(header, width);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], height);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(header);
        hash.AppendData(data);
        Id = Convert.ToHexString(hash.GetHashAndReset());
        levels.Add(new(width, height, data));
        while (width > 1 || height > 1)
        {
            int w = (width + 1) / 2, h = (height + 1) / 2;
            var next = new byte[w * h];
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * 2 * width + x * 2, j = i + (x * 2 + 1 < width ? 1 : 0);
                int dy = y * 2 + 1 < height ? width : 0;
                next[y * w + x] = (byte)((data[i] + data[j] + data[i + dy] + data[j + dy] + 2) / 4);
            }
            levels.Add(new(w, h, next));
            width = w;
            height = h;
            data = next;
        }
    }

    public bool Equals(BrushMask? other) => other?.Id == Id;
    public override bool Equals(object? obj) => Equals(obj as BrushMask);
    public override int GetHashCode() => Id.GetHashCode(StringComparison.Ordinal);

    public static void CheckSize(int width, int height)
    {
        if (width is < 1 or > DocumentLimits.MaxBrushSide || height is < 1 or > DocumentLimits.MaxBrushSide ||
            (long)width * height > DocumentLimits.MaxBrushSamples)
            throw new InvalidDataException("Brush image exceeds the supported dimensions.");
    }

    public static BrushMask FromPixels(SKBitmap image, SKBitmap? selection = null, bool alpha = false)
    {
        var area = selection == null ? SKRectI.Create(image.Width, image.Height) : Selections.SelectionMask.Bounds(selection);
        CheckSize(area.Width, area.Height);
        if (selection != null && (selection.Width != image.Width || selection.Height != image.Height ||
            selection.ColorType != SKColorType.Alpha8)) throw new ArgumentException(nameof(selection));
        var pixels = new PixelBuffer(image);
        var samples = new byte[area.Width * area.Height];
        for (int y = area.Top; y < area.Bottom; y++)
        for (int x = area.Left; x < area.Right; x++)
        {
            var color = pixels.Read(x, y);
            var amount = alpha ? color.A : color.A - (.2126f * color.R + .7152f * color.G + .0722f * color.B);
            var strength = selection == null ? 255 : selection.GetPixelSpan()[y * selection.RowBytes + x];
            samples[(y - area.Top) * area.Width + x - area.Left] = (byte)Math.Clamp(MathF.Round(amount * strength), 0, 255);
        }
        return new(area.Width, area.Height, samples);
    }

    internal Level AtScale(float pixelsPerTexel) => levels[Math.Clamp((int)MathF.Round(
        -MathF.Log2(Math.Max(.00001f, pixelsPerTexel))), 0, levels.Count - 1)];

    internal readonly record struct Level(int Width, int Height, byte[] Data)
    {
        // u and v are normalized to the source image. Only grain wraps.
        internal float Sample(float u, float v, bool wrap, bool invert)
        {
            if (wrap) { u -= MathF.Floor(u); v -= MathF.Floor(v); }
            else if (u < 0 || u >= 1 || v < 0 || v >= 1) return 0;
            var fx = u * Width - .5f;
            var fy = v * Height - .5f;
            int x = (int)MathF.Floor(fx), y = (int)MathF.Floor(fy);
            fx -= x;
            fy -= y;
            int x0 = x < 0 ? (wrap ? Width - 1 : 0) : x;
            int y0 = y < 0 ? (wrap ? Height - 1 : 0) : y;
            int x1 = x + 1 >= Width ? (wrap ? 0 : Width - 1) : x + 1;
            int y1 = y + 1 >= Height ? (wrap ? 0 : Height - 1) : y + 1;
            var a = Data[y0 * Width + x0] * (1 - fx) + Data[y0 * Width + x1] * fx;
            var b = Data[y1 * Width + x0] * (1 - fx) + Data[y1 * Width + x1] * fx;
            var value = (a + (b - a) * fy) / 255;
            return invert ? 1 - value : value;
        }
    }
}
