using Avalonia.Input;
using Layka.ColorManagement;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Controls;

public sealed partial class CanvasView
{
    private sealed record CopyPage(Artboard Board, string Name)
    {
        internal ViewportImage? Preview;
    }

    private sealed class ArtboardCopyGesture(Artboard source, IPointer pointer, CopyPage[] pages)
    {
        internal Artboard Source { get; } = source;
        internal IPointer Pointer { get; } = pointer;
        internal CopyPage[] Pages { get; } = pages;
        internal bool Visible;
        internal CancellationTokenSource? Cancellation;
    }

    private sealed record ArtboardCopyOverlay(SKRect Bounds, string Name, ViewportImage? Image, SKColor Outline);
    internal event Action<IReadOnlySet<Guid>?>? ArtboardCopySourceChanged;
    private ArtboardCopyGesture? artboardCopy;
    internal bool ArtboardCopyPreviewReady => artboardCopy?.Pages.All(p => p.Preview != null) == true;
    internal SKRect? ArtboardCopyPreviewBounds => ArtboardCopyBounds(session?.ActiveArtboard);

    private void BeginArtboardCopy(Artboard board, IPointer pointer)
    {
        var sources = session?.HasMultipleArtboardsSelected == true && session.IsArtboardSelected(board.Id)
            ? session.SelectedArtboards : [board];
        var suffix = " " + Locale.T("— copy");
        artboardCopy = new(board, pointer, sources.Select(b => new CopyPage(b, CopyName(b.Name, suffix))).ToArray());
        BeginArtboardTranslation(board, duplicate: true);
        drag = Drag.ArtboardCopy;
        UpdateCursor();
    }

    private static string CopyName(string name, string suffix)
    {
        if (name.Length + suffix.Length > Artboard.MaxNameLength)
        {
            var length = Artboard.MaxNameLength - suffix.Length;
            if (char.IsHighSurrogate(name[length - 1])) length--;
            name = name[..length].TrimEnd();
        }
        return name + suffix;
    }

    private void UpdateArtboardCopy()
    {
        if (artboardCopy is not { Visible: false } copy || Distance(pressScreen, cursorScreen) <= 2) return;
        copy.Visible = true;
        ArtboardCopySourceChanged?.Invoke(copy.Pages.Select(p => p.Board.Id).ToHashSet());
        StartArtboardCopyPreview(copy);
    }

    private void UpdateArtboardTranslation()
    {
        // Alt can arrive after mouse-down. Transfer the existing capture and keep copy mode
        // through button-up, just as when Alt was held from the start.
        if (drag == Drag.ArtboardMove && dragModifiers.HasFlag(KeyModifiers.Alt) &&
            movingArtboardPointer is { } pointer && movingArtboard is { IsPasteboard: false } source &&
            session?.ActiveArtboard != null && session.IsArtboardSelected(source.Id))
        {
            movingArtboardPointer = null;
            movingArtboard = null;
            BeginArtboardCopy(source, pointer);
        }
        UpdateArtboardOffset(currentDocument);
        if (drag == Drag.ArtboardCopy) UpdateArtboardCopy();
    }

    private async void StartArtboardCopyPreview(ArtboardCopyGesture copy)
    {
        using var cancellation = new CancellationTokenSource();
        copy.Cancellation = cancellation;
        try
        {
            var profile = DisplayProfile;
            // Bound the combined thumbnails to ~16 MiB and keep just one renderer in flight.
            var side = Math.Min(512, (int)Math.Sqrt(4 * 1024 * 1024 / copy.Pages.Length));
            foreach (var page in copy.Pages.OrderByDescending(p => p.Board.Id == copy.Source.Id))
            {
                SKBitmap? bitmap = null;
                try
                {
                    var snapshot = page.Board.Contents.Clone();
                    bitmap = await Task.Run(() => RenderArtboardCopy(snapshot, profile, cancellation.Token, side), cancellation.Token);
                    if (artboardCopy != copy) return;
                    page.Preview = new ViewportImage(bitmap, ownsPixels: true);
                    bitmap = null;
                    InvalidateCanvas();
                }
                catch (InvalidOperationException error) { System.Diagnostics.Trace.WriteLine(error); }
                finally { bitmap?.Dispose(); }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (OutOfMemoryException error)
        {
            System.Diagnostics.Trace.WriteLine(error);
        }
        finally { copy.Cancellation = null; }
    }

    private static SKBitmap RenderArtboardCopy(Document document, RgbProfile profile, CancellationToken token, int longestSide = 512)
    {
        var scale = Math.Min(1f, longestSide / (float)Math.Max(document.Width, document.Height));
        var width = Math.Max(1, (int)Math.Ceiling(document.Width * (double)scale));
        var height = Math.Max(1, (int)Math.Ceiling(document.Height * (double)scale));
        var bitmap = Pixels.NewWorkingColor(width, height, ColorDepth.Eight, profile);
        try
        {
            DocumentRenderer.Render(document, bitmap, SKRectI.Create(width, height), new RenderView(scale, SKPoint.Empty), new() { Cancellation = token });
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    private void FinishArtboardCopy(bool moved)
    {
        var copy = artboardCopy;
        var position = artboardPosition;
        ClearArtboardCopy();
        if (copy != null && moved && session != null)
        {
            try
            {
                session.DuplicateArtboards(copy.Source.Id, position.X, position.Y,
                    copy.Pages.ToDictionary(p => p.Board.Id, p => p.Name));
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            { Problem?.Invoke(Locale.Message(error.Message)); }
        }
        InvalidateCanvas();
    }

    private void ClearArtboardCopy()
    {
        if (artboardCopy is not { } copy) return;
        artboardCopy = null;
        if (copy.Visible) ArtboardCopySourceChanged?.Invoke(null);
        artboardSnaps = null;
        copy.Cancellation?.Cancel();
        foreach (var page in copy.Pages) page.Preview?.Release();
        if (drag == Drag.ArtboardCopy) drag = Drag.None;
        if (copy.Pointer.Captured == this) copy.Pointer.Capture(null);
        UpdateCursor();
    }

    private SKRect? ArtboardCopyBounds(Artboard? active)
    {
        if (active == null || artboardCopy is not { Visible: true } copy) return null;
        return SKRect.Create(artboardPosition.X - active.X, artboardPosition.Y - active.Y, copy.Source.Contents.Width, copy.Source.Contents.Height);
    }

    private ArtboardCopyOverlay[]? CaptureArtboardCopy(SKMatrix view, Artboard? active)
    {
        if (ArtboardCopyBounds(active) is not { } anchor || artboardCopy is not { } copy) return null;
        // Playback may run on the compositor thread, which cannot read Avalonia brushes.
        var outline = Palette.Pasteboard.Color.ToSkia();
        var overlays = new ArtboardCopyOverlay[copy.Pages.Length];
        for (var i = 0; i < copy.Pages.Length; i++)
        {
            var page = copy.Pages[i];
            var bounds = SKRect.Create(anchor.Left + (page.Board.X - copy.Source.X),
                anchor.Top + (page.Board.Y - copy.Source.Y), page.Board.Contents.Width, page.Board.Contents.Height);
            page.Preview?.Retain();
            overlays[i] = new(view.MapRect(bounds), page.Name, page.Preview, outline);
        }
        return overlays;
    }

    private static void DrawArtboardCopy(SKCanvas target, ArtboardCopyOverlay copy, SKFont font, SKColor accent)
    {
        var (bounds, title, image, outline) = copy;
        if (image != null)
        {
            DrawCheckerboard(target, bounds);
            target.DrawImage(image.Image, bounds, new SKSamplingOptions(SKFilterMode.Linear));
        }
        // Keep the footprint visible even before the thumbnail arrives or over identical artwork.
        using var paint = new SKPaint { Color = accent.WithAlpha(image == null ? (byte)112 : (byte)68), IsAntialias = true };
        target.DrawRect(bounds, paint);
        paint.Style = SKPaintStyle.Stroke;
        paint.Color = outline;
        paint.StrokeWidth = 3;
        target.DrawRect(bounds, paint);
        paint.Color = accent;
        paint.StrokeWidth = 1.5f;
        target.DrawRect(bounds, paint);
        paint.Style = SKPaintStyle.Fill;
        target.DrawText(title, bounds.Left, bounds.Top - 5, SKTextAlign.Left, font, paint);
    }

    private static void DrawArtboardFrame(SKCanvas target, SKRect rect, SKColor accent, bool edgeHandles = false)
    {
        using var paint = new SKPaint { Color = accent, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1 };
        target.DrawRect(rect, paint);
        paint.Style = SKPaintStyle.Fill;
        target.DrawRect(SKRect.Create(rect.Left - 2, rect.Top - 2, 4, 4), paint);
        target.DrawRect(SKRect.Create(rect.Right - 2, rect.Top - 2, 4, 4), paint);
        target.DrawRect(SKRect.Create(rect.Left - 2, rect.Bottom - 2, 4, 4), paint);
        target.DrawRect(SKRect.Create(rect.Right - 2, rect.Bottom - 2, 4, 4), paint);
        if (!edgeHandles) return;
        target.DrawRect(SKRect.Create(rect.MidX - 2, rect.Top - 2, 4, 4), paint);
        target.DrawRect(SKRect.Create(rect.MidX - 2, rect.Bottom - 2, 4, 4), paint);
        target.DrawRect(SKRect.Create(rect.Left - 2, rect.MidY - 2, 4, 4), paint);
        target.DrawRect(SKRect.Create(rect.Right - 2, rect.MidY - 2, 4, 4), paint);
    }
}
