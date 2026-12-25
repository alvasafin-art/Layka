using Layka.Model;
using SkiaSharp;

namespace Layka.IO;

/// <summary>
/// Imports SVG artwork as editable layers. ImageMagick supplies the appearance of unsupported drawings.
/// </summary>
public static partial class SvgImporter
{
    public static readonly string[] Extensions = [".svg"];

    /// <summary>Open, place and link SVG without converting unsupported artwork to pixels.</summary>
    public static Document LoadEditable(string path, out bool approximate, long budget, SKSizeI? fitting = null, double scale = 1)
    {
        using var stream = File.OpenRead(path);
        var source = SvgSource.Read(stream);
        return ReadCore(source, budget, fitting, scale, null, Path.GetDirectoryName(Path.GetFullPath(path)), true, out approximate)
            ?? throw new InvalidDataException("The SVG could not be opened as editable layers. Check the file and its dimensions.");
    }

    /// <summary>Compatibility import for callers explicitly requesting a rendered appearance.</summary>
    public static Document LoadSmartObject(string path, out bool rasterFallback, long budget, SKSizeI? fitting = null)
    {
        var fullPath = Path.GetFullPath(path);
        var basePath = Path.GetDirectoryName(fullPath);
        using (var stream = File.OpenRead(path))
            if (ReadVectors(stream, budget, fitting, 1, RasterizeBranchWithImageMagick, basePath) is { } vector)
            {
                rasterFallback = false;
                return vector;
            }
        rasterFallback = true;
        var pixels = Render(path, remainingPixels: budget / 2);
        var document = new Document(pixels.Width, pixels.Height);
        var layer = Layer.Raster(Path.GetFileNameWithoutExtension(path), pixels);
        document.Layers.Add(layer);
        document.SetActive(layer.Id);
        return document;
    }

    public static bool IsSvg(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The file rendered to fit inside <paramref name="fitting"/> (the canvas) when given, otherwise at the size it
    /// declares. Fitting happens as the file is drawn, not by scaling pixels afterwards, so a small icon placed on a
    /// large canvas comes in sharp. Tens to hundreds of milliseconds: call it off the UI thread.
    /// </summary>
    public static SKBitmap Render(string path, SKSizeI? fitting = null, long remainingPixels = long.MaxValue)
    {
        var name = Path.GetFileName(path);
        var magick = ImageMagick.Current ?? throw new InvalidDataException($"{name} is an SVG file. Opening one needs ImageMagick, which is not installed.");
        // Drawn at its declared size first: that is what the file says it is, and it is the answer when there is nothing to fit.
        var declared = ImageFiles.Load(new MemoryStream(magick.Rasterize(path, 1)), name, ColorDepth.Eight);
        try
        {
            var scale = fitting is { } fit ? Math.Min((double)fit.Width / declared.Width, (double)fit.Height / declared.Height) : 1;
            int width = Math.Max(1, (int)Math.Round(declared.Width * scale)), height = Math.Max(1, (int)Math.Round(declared.Height * scale));
            if (!DocumentLimits.FitsSurface(width, height) || (long)width * height > remainingPixels)
                throw new InvalidDataException($"{name} would be larger than the supported {DocumentLimits.MaxSide:N0} pixels a side and {DocumentLimits.MaxSurfaceMegapixels} megapixels, or than the document has room for.");
            if (Math.Abs(scale - 1) < 0.005) return declared;
            var fitted = ImageFiles.Load(new MemoryStream(magick.Rasterize(path, scale)), name, ColorDepth.Eight);
            declared.Dispose();
            return fitted;
        }
        catch
        {
            declared.Dispose();
            throw;
        }
    }
}
