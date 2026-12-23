using Avalonia.Input;
using Layka.Editing;
using Layka.IO;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App;

public partial class MainWindow
{
    private static readonly DataFormat<byte[]>[] PdfClipboardFormats =
        [DataFormat.CreateBytesPlatformFormat("PDF"), DataFormat.CreateBytesPlatformFormat("Portable Document Format"),
            DataFormat.CreateBytesPlatformFormat("application/pdf")];
    private static readonly DataFormat<byte[]>[] SvgClipboardFormats =
        [DataFormat.CreateBytesPlatformFormat("image/svg+xml"), DataFormat.CreateBytesPlatformFormat("SVG")];
    private static readonly DataFormat<byte[]> PngClipboardFormat = DataFormat.CreateBytesPlatformFormat("PNG");
    private const int MaxClipboardArtworkBytes = 64 * 1024 * 1024;

    private static void AddArtworkFormats(DataTransferItem item, ClipboardImage? image, ClipboardLayers? layers)
    {
        if (!OperatingSystem.IsWindows()) return;
        if (image != null)
            item.Set(PngClipboardFormat, () => Encode(() =>
            {
                using var png = image.Pixels.Encode(SKEncodedImageFormat.Png, 100);
                return png is { Size: > 0 and <= MaxClipboardArtworkBytes } ? png.ToArray() : null;
            }));

        if (layers?.Layers is not { } roots || !InterchangeVectors.CanWrite(roots)) return;
        var pdf = new Lazy<byte[]?>(() => Encode(() => InterchangeVectors.ClipboardPdf(roots)));
        foreach (var format in PdfClipboardFormats) item.Set(format, () => pdf.Value);
    }

    private static byte[]? Encode(Func<byte[]?> encode)
    {
        try { return encode() is { Length: > 0 and <= MaxClipboardArtworkBytes } bytes ? bytes : null; }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException) { return null; }
    }
    private async Task<(Document Artwork, bool IsSvg)?> ExternalClipboardArtwork(long budget)
    {
        if (!OperatingSystem.IsWindows() || Clipboard is not { } clipboard) return null;
        try
        {
            await clipboardPublication;
            using var data = await clipboard.TryGetDataAsync();
            if (data == null || copyToken is { } token && await data.TryGetValueAsync(CopyTokenFormat) == token) return null;
            foreach (var format in SvgClipboardFormats)
            {
                if (await data.TryGetValueAsync(format) is not { Length: > 0 and <= MaxClipboardArtworkBytes } bytes) continue;
                using var source = new MemoryStream(bytes, writable: false);
                var document = await Task.Run(() => SvgImporter.ReadVectors(source, budget));
                if (document != null) return (document, true);
            }
            var text = await data.TryGetValueAsync(DataFormat.Text);
            if (text is { Length: > 0 and <= MaxClipboardArtworkBytes } &&
                (text.TrimStart().StartsWith("<svg", StringComparison.OrdinalIgnoreCase)
                    || text.TrimStart().StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)))
            {
                using var source = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
                var document = await Task.Run(() => SvgImporter.ReadVectors(source, budget));
                if (document != null) return (document, true);
            }
            foreach (var format in PdfClipboardFormats)
            {
                if (await data.TryGetValueAsync(format) is not { Length: > 5 and <= MaxClipboardArtworkBytes } bytes
                    || !bytes.AsSpan(0, 5).SequenceEqual("%PDF-"u8)) continue;
                using var source = new MemoryStream(bytes, writable: false);
                var page = await Task.Run(() => PdfImporter.ClipboardPage(source, budget));
                return page == null ? null : (page, false);
            }
        }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException or System.Xml.XmlException or System.Runtime.InteropServices.ExternalException)
        {
            // An unusable interchange representation still permits the desktop bitmap.
        }
        return null;
    }
}
