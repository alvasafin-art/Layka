using Layka.Model;
using SkiaSharp;

namespace Layka.Editing;

public sealed partial class EditorSession
{
    // Focus still owns the only editable document. Selecting neighbours never opens their contents.
    private readonly HashSet<Guid> additionalArtboards = [];

    public bool IsArtboardSelected(Guid id) => ActiveLayer == null && !IsEditingChannel &&
        ActiveArtboard is { } active && (active.Id == id || additionalArtboards.Contains(id));

    public int SelectedArtboardCount => ActiveArtboard is { IsPasteboard: false } active && IsArtboardSelected(active.Id)
        ? 1 + additionalArtboards.Count : 0;
    public bool HasMultipleArtboardsSelected => additionalArtboards.Count > 0 && SelectedArtboardCount > 1;
    public IEnumerable<Artboard> SelectedArtboards => Artboards.Where(board => IsArtboardSelected(board.Id));

    public SKRectI ArtboardSelectionBounds => SelectedArtboards.Select(b => b.Bounds)
        .Aggregate(SKRectI.Empty, (bounds, rect) => bounds.IsEmpty ? rect : SKRectI.Union(bounds, rect));

    public void MoveSelectedArtboards(int dx, int dy) =>
        ArrangeArtboards("Move Artboards", SelectedArtboards, b => ((long)b.X + dx, (long)b.Y + dy));

    public void AlignArtboards(ObjectAlignment alignment)
    {
        var bounds = ArtboardSelectionBounds;
        ArrangeArtboards("Align Artboards", SelectedArtboards, b => alignment switch
        {
            ObjectAlignment.Left => (bounds.Left, b.Y),
            ObjectAlignment.Center => (bounds.Left + (bounds.Width - b.Contents.Width) / 2, b.Y),
            ObjectAlignment.Right => (bounds.Right - b.Contents.Width, b.Y),
            ObjectAlignment.Top => (b.X, bounds.Top),
            ObjectAlignment.Middle => (b.X, bounds.Top + (bounds.Height - b.Contents.Height) / 2),
            ObjectAlignment.Bottom => (b.X, bounds.Bottom - b.Contents.Height),
            _ => (b.X, b.Y)
        });
    }

    public void DistributeArtboardGaps(bool horizontal, int? spacing = null)
    {
        int Start(Artboard b) => horizontal ? b.X : b.Y;
        int Size(Artboard b) => horizontal ? b.Contents.Width : b.Contents.Height;
        var ordered = SelectedArtboards.OrderBy(Start).ToArray();
        if (ordered.Length < (spacing.HasValue ? 2 : 3)) return;

        var span = Start(ordered[^1]) + Size(ordered[^1]) - Start(ordered[0]);
        var gap = spacing ?? (span - ordered.Sum(Size)) / (double)(ordered.Length - 1);
        long cursor = Start(ordered[0]);
        var index = 0;
        ArrangeArtboards("Distribute Artboards", ordered, b =>
        {
            // Round accumulated spacing so fractional gaps never shift the far endpoint.
            var start = cursor + (long)Math.Round(index++ * gap);
            cursor += Size(b);
            return horizontal ? (start, b.Y) : (b.X, start);
        });
    }

    private void ArrangeArtboards(string name, IEnumerable<Artboard> boards, Func<Artboard, (long X, long Y)> position)
    {
        if (!HasMultipleArtboardsSelected || project == null || IsInteracting && !IsInTransaction) return;
        var changes = new Dictionary<Guid, SKPointI>();
        foreach (var board in boards)
        {
            var (x, y) = position(board);
            if (x is < -Artboard.MaxPosition or > Artboard.MaxPosition || y is < -Artboard.MaxPosition or > Artboard.MaxPosition)
            {
                Problem?.Invoke("The artboard position is outside the supported range.");
                return;
            }
            if (x != board.X || y != board.Y) changes.Add(board.Id, new((int)x, (int)y));
        }
        if (changes.Count == 0) return;

        var before = ActiveArtboard;
        Apply(name, () =>
        {
            for (var i = 0; i < project.ArtboardItems.Count; i++)
            {
                var board = project.ArtboardItems[i];
                if (!changes.TryGetValue(board.Id, out var point)) continue;
                var moved = board with { X = point.X, Y = point.Y };
                project.ArtboardItems[i] = moved;
                if (board.Id == before?.Id) ActiveArtboard = moved;
            }
        });
        FinishArtboardChange(before);
    }
}
