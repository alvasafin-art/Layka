using System.Text.Json;
using Layka.Model;

namespace Layka.App.AI;

/// <summary>Fit to service constraints and the editor's single-surface limits.</summary>
internal sealed record ImageFramePolicy(int Multiple, int Minimum, int Maximum,
    long PixelBudget = DocumentLimits.MaxSurfacePixels, double MaxRatio = double.PositiveInfinity)
{
    internal (int Width, int Height) Fit(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var landscape = width >= height;
        var longer = Math.Max(width, height);
        var shorter = Math.Min(width, height);
        var ratio = Math.Min((double)longer / shorter, Math.Min(MaxRatio,
            Math.Min((double)Maximum / Minimum, (double)PixelBudget / Minimum / Minimum)));
        var edge = Math.Min(Math.Max(longer, Minimum * ratio),
            Math.Min(Maximum, Math.Sqrt(PixelBudget * ratio)));
        int Snap(double n) => Math.Clamp((int)Math.Round(n / Multiple) * Multiple, Minimum, Maximum);
        int w = Snap(edge), h = Snap(edge / ratio);
        // Rounding up must not exceed the area or invert a nearly square frame.
        var squareEdge = (int)Math.Sqrt(PixelBudget) / Multiple * Multiple;
        if (h > squareEdge) w = h = squareEdge;
        var bound = Math.Min(PixelBudget / h, (long)Math.Min(Maximum, h * MaxRatio));
        if (w > bound) w = (int)(bound / Multiple) * Multiple;
        return landscape ? (w, h) : (h, w);
    }

    // Only accept a complete pair of explicit integer ranges. A lone "width"
    // or a provider-specific union is not a custom-size contract.
    internal const string CatalogKey = "image_frame_grid";
    internal static string[]? FromSchema(JsonElement properties)
    {
        if (!Read("width", out var width) || !Read("height", out var height) || width != height) return null;
        return [width.Step.ToString(), width.Min.ToString(), width.Max.ToString()];

        bool Read(string key, out (int Step, int Min, int Max) range)
        {
            range = default;
            if (!properties.TryGetProperty(key, out var field) || field.ValueKind != JsonValueKind.Object ||
                DirectImageCatalogMetadata.IsDenied(field) || field.TryGetProperty("enum", out _) ||
                !field.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || !type.ValueEquals("integer") ||
                !Number("minimum", out int min) || !Number("maximum", out int max) ||
                !Number("multipleOf", out int step)) return false;
            range = (step, min, max);
            return Create(step, min, max) != null;

            bool Number(string name, out int n)
            {
                n = 0;
                return field.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out n);
            }
        }
    }

    internal static ImageFramePolicy? FromCatalog(IReadOnlyDictionary<string, string[]>? fields) =>
        fields?.GetValueOrDefault(CatalogKey) is [var step, var minimum, var maximum] &&
        int.TryParse(step, out var grid) && int.TryParse(minimum, out var min) && int.TryParse(maximum, out var max)
            ? Create(grid, min, max) : null;

    private static ImageFramePolicy? Create(int step, int min, int max)
    {
        if (step <= 0 || step > DocumentLimits.MaxSide || min < 0 || min > DocumentLimits.MaxSide) return null;
        int first = Math.Max(1, (min + step - 1) / step) * step;
        int last = Math.Min(max, DocumentLimits.MaxSide) / step * step;
        return first <= last && (long)first * first <= DocumentLimits.MaxSurfacePixels
            ? new(step, first, last) : null;
    }
}
