using Layka.Model;
using SkiaSharp;

namespace Layka.Editing;

/// <summary>World-space targets for one gesture. A duplicate can align with its original.</summary>
public sealed class ArtboardSnapIndex
{
    private readonly SKRect[] neighbors;
    private readonly SKRect box;
    private readonly SpacingIndex spacing;

    public ArtboardSnapIndex(IEnumerable<Artboard> boards, Artboard source, bool duplicate)
    {
        neighbors = boards.Where(b => !b.IsPasteboard && (duplicate || b.Id != source.Id))
            .Select(b => (SKRect)b.Bounds).ToArray();
        box = SKRect.Create(source.Contents.Width, source.Contents.Height);
        spacing = new(neighbors);
    }

    public (SKPointI Position, float? X, float? Y, GapGuide[] Gaps) Move(
        SKPointI position, float tolerance, bool? horizontal)
    {
        var (x, lineX) = Align(position.X, box.Width, true, horizontal == false);
        var (y, lineY) = Align(position.Y, box.Height, false, horizontal == true);
        var snap = spacing.Resolve(box, position.X, position.Y, tolerance, horizontal,
            x, y, lineX, lineY, wholePixels: true);
        return (new((int)snap.Dx, (int)snap.Dy), snap.X, snap.Y, snap.Gaps);

        (float Position, float? Line) Align(float start, float size, bool across, bool locked)
        {
            float best = tolerance, result = start;
            float? line = null;
            foreach (var b in neighbors)
            {
                var low = across ? b.Left : b.Top;
                var high = across ? b.Right : b.Bottom;
                Consider(low, low);
                Consider(high - size, high);
                Consider(high, high);
                Consider(low - size, low);
                Consider((low + high - size) / 2, (low + high) / 2);
            }
            return (result, line);

            void Consider(float candidate, float guide)
            {
                // A board has an integer origin, even when its center lies between pixels.
                var target = MathF.Round(candidate);
                var distance = Math.Abs(target - start);
                if (distance >= best || locked && distance != 0 || Math.Abs(target) > Artboard.MaxPosition) return;
                (best, result, line) = (distance, target, guide);
            }
        }
    }
}
