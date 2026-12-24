using SkiaSharp;

namespace Layka.App.AI;

/// <summary>One response. Ownership transfers only when a plane is taken by the caller.</summary>
internal sealed class ImageGenerationResult : IDisposable
{
    internal List<SKBitmap> Images { get; } = [];
    internal byte[]? Svg { get; set; }

    internal SKBitmap TakeFirst()
    {
        if (Images.Count == 0) throw new InvalidDataException("The provider returned no image.");
        var first = Images[0];
        Images.RemoveAt(0);
        return first;
    }

    public void Dispose()
    {
        foreach (var image in Images) image.Dispose();
        Images.Clear();
    }
}
