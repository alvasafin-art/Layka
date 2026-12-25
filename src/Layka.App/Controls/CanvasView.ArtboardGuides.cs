using Avalonia;
using Avalonia.Input;
using Layka.Editing;
using Layka.Model;
using SkiaSharp;

namespace Layka.App.Controls;

public sealed partial class CanvasView
{
    private ArtboardSnapIndex? artboardSnaps;
    private SKPointI artboardPosition;
    private float? artboardLineX, artboardLineY;
    private GapGuide[] artboardGaps = [];

    private void BeginArtboardTranslation(Artboard board, bool duplicate)
    {
        artboardPosition = new(board.X, board.Y);
        artboardSnaps = session?.ActiveArtboard == null ? null : new(
            session.VisibleArtboards.Where(b => duplicate || !session.HasMultipleArtboardsSelected || !session.IsArtboardSelected(b.Id)),
            board, duplicate);
        artboardLineX = artboardLineY = null;
        artboardGaps = [];
    }

    private void UpdateArtboardOffset(SKPoint end)
    {
        if ((artboardCopy?.Source ?? movingArtboard) is not { } board) return;
        var delta = ConstrainTranslation(end - pressDocument, dragModifiers.HasFlag(KeyModifiers.Shift));
        artboardPosition = new(Limit(board.X + delta.X), Limit(board.Y + delta.Y));
        artboardLineX = artboardLineY = null;
        artboardGaps = [];
        if (artboardSnaps != null && session?.View is { Snap: true, SnapToDocumentBounds: true } &&
            !dragModifiers.HasFlag(KeyModifiers.Control))
            (artboardPosition, artboardLineX, artboardLineY, artboardGaps) =
                artboardSnaps.Move(artboardPosition, (float)(6 / UnitsPerPixel), horizontalDrag);

        static int Limit(float value) => (int)Math.Clamp(Math.Round(value), -Artboard.MaxPosition, Artboard.MaxPosition);
    }

    private Action<SKCanvas>? CaptureArtboardGuides(Artboard? active, Size size)
    {
        if (artboardSnaps == null || active == null || Distance(pressScreen, cursorScreen) <= 2 ||
            artboardLineX == null && artboardLineY == null && artboardGaps.Length == 0) return null;

        // The active page pans during a move. Measurements stay fixed to the workspace.
        var world = PageView(ToScreen(new(-active.X, -active.Y)));
        var x = artboardLineX;
        var y = artboardLineY;
        var hair = 1f / (float)Scaling;
        var gaps = artboardGaps.Length == 0 ? null : CaptureGapGuides(artboardGaps, world, hair);
        return canvas =>
        {
            using var paint = new SKPaint { Color = new SKColor(0xFF, 0x3D, 0xC8), StrokeWidth = hair };
            if (x is { } vertical)
            {
                var at = world.MapPoint(new(vertical, 0)).X;
                canvas.DrawLine(at, 0, at, (float)size.Height, paint);
            }
            if (y is { } horizontal)
            {
                var at = world.MapPoint(new(0, horizontal)).Y;
                canvas.DrawLine(0, at, (float)size.Width, at, paint);
            }
            gaps?.Invoke(canvas);
        };
    }
}
