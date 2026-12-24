using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.IO;

public static class PageExport
{
    public static byte[] Encode(SKBitmap bitmap, ExportFormat format, double resolution,
        Document? document = null, RasterExportOptions options = default)
    {
        if (format == ExportFormat.Svg && document != null)
        {
            if (SvgExport.TryEncode(document, bitmap.Width, bitmap.Height, options) is { } editable) return editable;
            if (document.AllLayers().Any(layer => layer.Visible && (layer.Shape != null || layer.Text != null)) &&
                (!InterchangeVectors.CanWrite(document.Layers) || document.SceneCamera != null ||
                 document.AllLayers().Any(layer => layer.Opacity < 1)))
                throw new InvalidDataException("These layers cannot be exported as editable SVG. Save the project or simplify the effects and text formatting.");
        }
        using var output = new MemoryStream();
        void Draw(SKCanvas canvas)
        {
            if (document == null || !InterchangeVectors.CanWrite(document.Layers) || document.SceneCamera != null ||
                format == ExportFormat.Svg && document.AllLayers().Any(layer => layer.Opacity < 1))
            {
                using var image = SKImage.FromBitmap(bitmap);
                canvas.DrawImage(image, 0, 0);
                return;
            }
            if (options.Background != ExportBackground.Transparent)
            {
                using var background = new SKPaint { Color = options.Background == ExportBackground.White ? SKColors.White : SKColors.Black };
                canvas.DrawRect(SKRect.Create(bitmap.Width, bitmap.Height), background);
            }
            int pad = options.IncludeBleed ? RasterExportOptions.Bleed(document) : 0;
            canvas.Scale((float)bitmap.Width / (document.Width + 2 * pad), (float)bitmap.Height / (document.Height + 2 * pad));
            canvas.Translate(pad, pad);
            InterchangeVectors.Draw(canvas, document.Layers);
        }

        if (format == ExportFormat.Pdf)
        {
            float scale = (float)(72d / resolution);
            using var pdf = SKDocument.CreatePdf(output) ?? throw new IOException("PDF encoder unavailable.");
            var page = pdf.BeginPage(bitmap.Width * scale, bitmap.Height * scale);
            page.Scale(scale);
            Draw(page);
            pdf.EndPage();
            pdf.Close();
        }
        else if (format == ExportFormat.Svg)
        {
            using var svg = SKSvgCanvas.Create(SKRect.Create(bitmap.Width, bitmap.Height), output);
            Draw(svg);
        }
        else throw new ArgumentOutOfRangeException(nameof(format));
        return output.ToArray();
    }

    public static void Save(string path, byte[] bytes, CancellationToken cancellation)
    {
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            if (bytes.Length == 0) throw new IOException("The image could not be encoded.");
            File.WriteAllBytes(temp, bytes);
            cancellation.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
