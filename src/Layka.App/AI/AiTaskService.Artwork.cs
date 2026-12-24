using Layka.AI;
using Layka.Editing;
using Layka.IO;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.AI;

public sealed partial class AiTaskService
{
    // Transports own decoding, framing and capability negotiation. Both deliver a single
    // source or bottom-to-top planes, never a preview or a set of comparison variants.
    internal static async Task ApplyArtworkAsync(EditorSession target, AiTaskKind task, byte[]? svg,
        List<SKBitmap> images, SKRectI bounds, Func<bool>? available, Guid? board, CancellationToken token, bool allowTransaction = false)
    {
        var budget = DocumentLimits.DocumentPixelBudget - target.Document.RasterPixels();
        if (task == AiTaskKind.GenerateSvg)
        {
            if (svg == null) throw new InvalidDataException(Locale.T("The provider returned no SVG source."));
            using var stream = new MemoryStream(svg, writable: false);
            var source = SvgSource.Read(stream);
            var content = await Task.Run(() => SvgImporter.ReadVectors(source, budget, new(bounds.Width, bounds.Height)), token)
                ?? throw new InvalidDataException(Locale.T("This SVG uses unsupported artwork. No preview was substituted."));
            try
            {
                if (!content.AllLayers().Any(layer => layer.Shape != null || layer.Text != null))
                    throw new InvalidDataException(Locale.T("This SVG contains no editable shapes or text."));
                await WaitForResultTargetAsync(target, available, token, board, allowTransaction);
                target.PlaceSvg(content, "SVG", new(bounds.Left + bounds.Width / 2f, bounds.Top + bounds.Height / 2f), source);
            }
            catch
            {
                foreach (var layer in content.AllLayers()) layer.Pixels?.Dispose();
                throw;
            }
            return;
        }

        if (task != AiTaskKind.DecomposeImage) throw new ArgumentOutOfRangeException(nameof(task));
        if (images.Count < 2 || images.Any(image => image.Info.Size != images[0].Info.Size))
            throw new InvalidDataException(Locale.T("Expected separate layers with the same canvas size."));
        if (images.Count + 1 + target.Document.AllLayers().Count() > EditorSession.MaxLayers ||
            images.Sum(PixelUnits) * (target.Document.Depth == ColorDepth.Sixteen ? 4 : 1) > budget)
            throw new InvalidOperationException(Locale.T("The generated layers exceed the document limits."));
        await Task.Run(() =>
        {
            if (!Pixels.HasVisiblePixel(images[0]))
                throw new InvalidDataException(Locale.T("The provider returned an empty background layer."));
            foreach (var plane in images.Skip(1))
            {
                token.ThrowIfCancellationRequested();
                using var pixels = plane.PeekPixels();
                if (pixels.ComputeIsOpaque() || !Pixels.HasVisiblePixel(plane))
                    throw new InvalidDataException(Locale.T("The foreground layers must contain both artwork and transparency."));
            }
        }, token);
        await WaitForResultTargetAsync(target, available, token, board, allowTransaction);
        var frame = Fit(images[0], bounds);
        var placement = new SKRect(frame.Left, frame.Top, frame.Right, frame.Bottom);
        var layers = images.Select((image, index) =>
            new AiOutput(index == 0 ? "Background" : $"Layer {index}", image, Bounds: placement)).ToList();
        target.InsertAiOutput(task, layers, group: true, atTop: true);
        images.Clear();
    }
}
