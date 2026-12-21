#if BUNDLED_IMAGEMAGICK
using Layka.IO;
using SkiaSharp;

namespace Layka.App;

/// <summary>Package smoke test: resolve and exercise the same backend used by the editor.</summary>
internal static class ImageCodecSmoke
{
    internal static int Run(string directory)
    {
        try
        {
            IO.ImageMagick.Bundled = BundledImageMagick.TryLoad;
            if (IO.ImageMagick.Current is not BundledImageMagick magick)
                throw new InvalidOperationException("The package did not load its own ImageMagick.");
            foreach (var file in new[] { "sample.heic", "sample.heif", "sample.avif", "sample.svg", "sample.tiff", "sample.dng" })
            {
                var path = Path.Combine(directory, file);
                if (RawImporter.IsRaw(path))
                {
                    var raw = RawImporter.Decode(path);
                    if (raw.Width < 1 || raw.Height < 1) throw new InvalidDataException("The RAW decoder produced no pixels.");
                }
                else
                {
                    using var pixels = SKBitmap.Decode(SvgImporter.IsSvg(path) ? magick.Rasterize(path, 1) : magick.Convert(path, ImageMagickOutput.Png));
                    if (pixels is not { Width: > 0, Height: > 0 }) throw new InvalidDataException("The decoder produced no pixels for " + file);
                }
                Console.WriteLine("Decoded " + file);
            }
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
#endif
