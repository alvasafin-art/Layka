using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;
using Geometry = Layka.Model.Geometry;

namespace Layka.App.Controls;

public sealed partial class CanvasView
{
    private const int StrokePreviewTileSide = 64;
    private readonly BrushCursorOverlay brushCursorOverlay;
    private readonly StrokePreviewSurface strokePreview = new() { IsHitTestVisible = false };
    private StrokePreviewFrame? strokePreviewFrame;
    private bool strokePreviewDisplayed;
    private bool verifyCommittedStroke;
    private long strokePreviewGeneration, strokePreviewVersion = -1, reusableStrokeVersion = -1;
    private StrokeReceipt? presentedStroke;

    private sealed record StrokePreviewFrame(Size Size, SKRect Screen, SKRectI Source, SKRect Target, float Scaling,
        float PixelSize, bool Nearest, StrokePreviewScratch Scratch);
    private sealed record StrokePreviewTile(ViewportImage Image, SKRectI Pixels, SKRect Bounds);
    private sealed record StrokeReceipt(WeakReference<CanvasView> Owner, PresentedFrame Frame, long Generation);
    private sealed record StrokePreviewUpdate(StrokePreviewFrame Frame, Dictionary<SKPointI, StrokePreviewTile>? Tiles, StrokeReceipt Receipt);
    private static readonly Dictionary<(int Width, int Height), Stack<SKBitmap>> freeStrokeTiles = [];
    private static int freeTileCount;
    private static readonly Stack<Dictionary<SKPointI, StrokePreviewTile>> freeUpdates = new();

    private static SKBitmap RentStrokeTile(int w, int h)
    {
        lock (freeStrokeTiles)
        {
            if (freeStrokeTiles.TryGetValue((w, h), out var stack))
            {
                var bitmap = stack.Pop();
                freeTileCount--;
                if (stack.Count == 0) freeStrokeTiles.Remove((w, h));
                return bitmap;
            }
        }
        return Pixels.NewColor(w, h);
    }

    // The backing frame is immutable while this overlay is active. Seed each tile from
    // it once, then overwrite only the changed pixels in the stroke's private viewport.
    private sealed class StrokePreviewScratch
    {
        private readonly Dictionary<SKPointI, SKRectI> seeded = [];
        private SKBitmap? bitmap;
        private int owners = 1;
        private long fastArea;
        private int fastFrames;

        // Learn the cost separately for each stroke. Cold setup, slow kernels
        // and large changes retain the asynchronous rendering path.
        internal void RecordRender(FramePlan plan, double elapsedMs)
        {
            fastArea = plan.Regions.Sum(r => (long)r.Width * r.Height);
            fastFrames = elapsedMs <= 4 ? fastFrames + 1 : 0;
        }

        internal bool CanRenderLocally(FramePlan plan) =>
            fastFrames >= 2 && plan.Regions is [var patch] &&
            (long)patch.Width * patch.Height <= Math.Min(fastArea * 5 / 4, plan.Grid.Scale == 1 ? 65536 : 16384);

        internal void Retain() => Interlocked.Increment(ref owners);
        internal void Release() { if (Interlocked.Decrement(ref owners) == 0) bitmap?.Dispose(); }

        internal SKBitmap Prepare(FramePlan plan, SKBitmap baseline)
        {
            var target = bitmap ??= Pixels.NewWorkingColor(plan.Grid.Width, plan.Grid.Height, ColorDepth.Eight, plan.ViewStamp.Profile);
            foreach (var (key, part) in StrokeParts(plan.TileRegions))
                if (!seeded.ContainsKey(key))
                {
                    CopyFrameRows(baseline, target, part, SKPointI.Empty);
                    seeded.Add(key, part);
                }
            return target;
        }

        internal SKRectI[] CopyTo(SKBitmap target, SKRectI[] damage)
        {
            if (bitmap == null || seeded.Count == 0) return damage;
            var regions = seeded.Values.ToArray();
            foreach (var region in regions) CopyFrameRows(bitmap, target, region, SKPointI.Empty);
            return CanvasFrameDamage.Except(damage, regions);
        }

        internal bool MatchesPresentation(SKBitmap canonical, SKBitmap baseline, SKRectI[] damage, SKRectI visible)
        {
            if (bitmap == null || seeded.Count == 0) return false;
            var tiles = seeded.Values.ToArray();
            foreach (var tile in tiles)
                if (!SameRows(canonical, bitmap, tile)) return false;
            foreach (var remaining in CanvasFrameDamage.Except(damage, tiles))
                if (!SameRows(canonical, baseline, Geometry.Intersect(remaining, visible))) return false;
            return true;
        }

        private static bool SameRows(SKBitmap a, SKBitmap b, SKRectI area)
        {
            if (area.IsEmpty) return true;
            var left = area.Left * 4;
            var bytes = area.Width * 4;
            var first = a.GetPixelSpan();
            var second = b.GetPixelSpan();
            for (var y = area.Top; y < area.Bottom; y++)
                if (!first.Slice(y * a.RowBytes + left, bytes).SequenceEqual(second.Slice(y * b.RowBytes + left, bytes)))
                    return false;
            return true;
        }
    }

    private enum ClearStroke { Invalidate, ReplacedByViewport }

    private void ResetStrokePreview(bool viewportReplacingStroke = false)
    {
        Interlocked.Increment(ref strokePreviewGeneration);
        strokePreviewVersion = -1;
        reusableStrokeVersion = -1;
        strokePreviewFrame?.Scratch.Release();
        strokePreviewFrame = null;
        if (!strokePreviewDisplayed) return;
        strokePreviewDisplayed = false;
        strokePreview.Send(viewportReplacingStroke ? ClearStroke.ReplacedByViewport : ClearStroke.Invalidate);
    }

    private void PrepareStrokePreview(Size size, SKRect screen, SKRect source, SKRect target, float scaling, bool nearest)
    {
        if (publishedFrameVersion != frameVersion || publishedFrame?.ViewStamp != CurrentFrameView || viewStale || !viewDirty.IsEmpty) return;
        if (source.IsEmpty || target.IsEmpty) return;
        var devicePixelSize = MathF.Round(target.Width * scaling / source.Width);
        // Scratch and the immutable baseline use the same monitor profile. The tile
        // pool only carries their display bytes. ViewportImage strips color metadata
        // for both paths, so the compositor must not apply a second conversion.
        if (!strokePreview.Ready
            || source.Left != MathF.Round(source.Left) || source.Top != MathF.Round(source.Top)
            || devicePixelSize < 1 || !nearest && (devicePixelSize != 1
                || MathF.Abs(target.Left * scaling - MathF.Round(target.Left * scaling)) > .001f
                || MathF.Abs(target.Top * scaling - MathF.Round(target.Top * scaling)) > .001f)
            || MathF.Abs(target.Width * scaling - source.Width * devicePixelSize) > .001f
            || MathF.Abs(target.Height * scaling - source.Height * devicePixelSize) > .001f) return;

        // On a nearest-neighbor grid with integral magnification, a fractional pan
        // shifts every tile by the same amount. Linear draws need pixel alignment
        // so they never sample past the edge of an isolated tile.
        strokePreviewFrame = new(size, screen, Geometry.RoundOut(source), target, scaling, devicePixelSize / scaling, nearest, new());
        strokePreviewVersion = frameVersion;
    }

    internal Func<bool> IsRemoteDisplay { get; set; } = static () =>
        Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime &&
        Program.IsRemoteSession;

    private FramePlan PlanStrokeTiles(FramePlan plan)
    {
        // A remote desktop can present the independent tile overlay and the
        // baseline in different frames. Publish one composed viewport instead.
        if (IsRemoteDisplay()) return plan;
        if (strokePreviewFrame is not { } frame || !strokePreview.Ready || session is not { IsStroking: true }
            || drag is not (Drag.None or Drag.Stroke) || session.Selection != null || viewStale
            || session.IsEditingAlphaChannel || session.VisibleRgbChannels != RgbChannels.All
            || session.Document.SceneCamera is { HasMotion: true } || publishedFrameVersion > strokePreviewVersion
            || frame.Size != Bounds.Size || frame.Scaling != (float)Scaling || publishedFrame?.ViewStamp != plan.ViewStamp
            || publishedFrame?.Grid != plan.Grid || plan.Regions.Length == 0 || zoom >= 8 && ShowPixelGrid)
            return plan;

        const int side = StrokePreviewTileSide;
        var visible = SKRect.Intersect(frame.Screen, SKRect.Create((float)frame.Size.Width, (float)frame.Size.Height));
        var regions = CanvasFrameDamage.Merge(frameDamage.Where(d => d.Version > strokePreviewVersion && d.Area != null).Select(d =>
        {
            var damage = d.Area!.Value;
            damage.Inflate(2, 2);
            return Geometry.Intersect(damage, frame.Source);
        }).Where(r => !r.IsEmpty && StrokePreviewBounds(frame, r).IntersectsWith(visible)));
        if (regions.Length == 0) return plan;
        var covered = CanvasFrameDamage.Merge(regions.Select(r => Geometry.Intersect(new SKRectI(
            r.Left / side * side, r.Top / side * side, (r.Right + side - 1) / side * side,
            (r.Bottom + side - 1) / side * side), frame.Source)));
        var pixels = covered.Sum(r => (long)r.Width * r.Height);
        var window = (long)frame.Source.Width * frame.Source.Height;
        if (frame.Nearest ? pixels * 4 > window * 3 : pixels * 3 > window) return plan;
        return plan with { Regions = regions, StrokeTiles = frame, TileRegions = covered, StrokeGeneration = strokePreviewGeneration };
    }

    private static IEnumerable<(SKPointI Key, SKRectI Area)> StrokeParts(SKRectI[] regions)
    {
        const int side = StrokePreviewTileSide;
        foreach (var covered in regions)
        for (var y = covered.Top / side * side; y < covered.Bottom; y += side)
        for (var x = covered.Left / side * side; x < covered.Right; x += side)
            yield return (new(x, y), Geometry.Intersect(SKRectI.Create(x, y, side, side), covered));
    }

    private static Dictionary<SKPointI, StrokePreviewTile> CreateStrokeTiles(SKBitmap scratch, FramePlan plan)
    {
        Dictionary<SKPointI, StrokePreviewTile> replacements;
        lock (freeUpdates) replacements = freeUpdates.TryPop(out var saved) ? saved : [];
        try
        {
            var frame = plan.StrokeTiles!;
            foreach (var (key, part) in StrokeParts(plan.TileRegions))
            {
                var tile = RentStrokeTile(part.Width, part.Height);
                try
                {
                    CopyFrameRows(scratch, tile, SKRectI.Create(0, 0, part.Width, part.Height), new(part.Left, part.Top));
                    var target = StrokePreviewBounds(frame, part);
                    var local = part;
                    local.Offset(-frame.Source.Left, -frame.Source.Top);
                    replacements.Add(key, new(new(tile, released: () => ReturnStrokeTile(tile)), local, target));
                }
                catch { ReturnStrokeTile(tile); throw; }
            }
            return replacements;
        }
        catch { ReleaseStrokeTiles(replacements); throw; }
    }

    private static void ReleaseStrokeTiles(Dictionary<SKPointI, StrokePreviewTile> tiles)
    {
        foreach (var tile in tiles.Values) tile.Image.Release();
        RecycleStrokeTiles(tiles);
    }

    private static void RecycleStrokeTiles(Dictionary<SKPointI, StrokePreviewTile> tiles)
    {
        tiles.Clear();
        lock (freeUpdates) if (freeUpdates.Count < 4) freeUpdates.Push(tiles);
    }

    private void PublishStrokeTiles(FrameWork work, Dictionary<SKPointI, StrokePreviewTile> tiles)
    {
        var frame = work.Plan.StrokeTiles!;
        SendStrokePresentation(work, frame, tiles, work.Plan.StrokeGeneration);
    }

    private bool PublishCommittedStroke(FrameWork work, StrokePreviewFrame frame)
    {
        if (!ReferenceEquals(strokePreviewFrame, frame) || !strokePreview.Ready || !strokePreviewDisplayed) return false;
        var bounds = Geometry.Intersect(work.Plan.Damage, frame.Source);
        if (bounds.IsEmpty) return false;
        // The retained tiles already contain the exact pixels now in the backing
        // frame. Present them once more with its receipt, without rebuilding the
        // canvas scene just to replace identical pixels.
        SendStrokePresentation(work, frame, null, strokePreviewGeneration);
        return true;
    }

    private void SendStrokePresentation(FrameWork work, StrokePreviewFrame frame,
        Dictionary<SKPointI, StrokePreviewTile>? tiles, long generation)
    {
#if CANVAS_PERFORMANCE
        TraceStrokeFrame?.Invoke("tiles", work.Version);
#endif
        strokePreviewDisplayed = true;
        strokePreviewVersion = work.Version;
        var receipt = new StrokeReceipt(new(this),
            new(++frameDrawOrder, work.Version, work.Epoch, work.Plan.ViewStamp, work.InputAt), generation);
        strokePreview.Send(new StrokePreviewUpdate(frame, tiles, receipt));
    }

    private static SKRect StrokePreviewBounds(StrokePreviewFrame frame, SKRectI pixels) =>
        SKRect.Create(frame.Target.Left + (pixels.Left - frame.Source.Left) * frame.PixelSize,
            frame.Target.Top + (pixels.Top - frame.Source.Top) * frame.PixelSize,
            pixels.Width * frame.PixelSize, pixels.Height * frame.PixelSize);

    // The render thread holds an immutable snapshot. Submit it in the same scene
    // update as the brush outline rather than invalidating a second composition visual.
    private sealed class StrokePreviewSurface : Panel
    {
        // Keep a small number of independent draw operations. Avalonia damages
        // a visual's old and new bounds on every update. Recording the entire
        // trail as one operation makes repaint cost grow with stroke length.
        private const int GroupSide = 4 * StrokePreviewTileSide;
        private readonly Dictionary<SKPointI, TileGroup> groups = [];
        private readonly Stack<TileGroup> spare = [];
        private readonly HashSet<TileGroup> pending = [];
        private StrokeReceipt? submitted;
        public bool Ready { get; private set; }

        public void Send(object message)
        {
            if (message is StrokePreviewUpdate update)
            {
                if (submitted != null && submitted.Owner.TryGetTarget(out var view) &&
                    ReferenceEquals(Volatile.Read(ref view.presentedStroke), submitted)) pending.Clear();
                if (update.Tiles is { } replacements)
                {
                    // Expanded tiles can extend beyond a clipped viewport. No
                    // presentation may depend on drawing an invisible group.
                    var frame = update.Frame;
                    var visible = SKRect.Intersect(frame.Screen, SKRect.Create((float)frame.Size.Width, (float)frame.Size.Height));
                    foreach (var (key, tile) in replacements)
                    {
                        if (!tile.Bounds.IntersectsWith(visible))
                        {
                            tile.Image.Release();
                            continue;
                        }
                        var cell = new SKPointI(key.X / GroupSide, key.Y / GroupSide);
                        if (!groups.TryGetValue(cell, out var group))
                        {
                            if (!spare.TryPop(out group))
                            {
                                group = new TileGroup { IsHitTestVisible = false };
                                Children.Add(group);
                            }
                            groups.Add(cell, group);
                        }
                        group.Replace(key, tile);
                        pending.Add(group);
                    }
                    RecycleStrokeTiles(replacements);
                }
                // A commit can reuse all tiles. It still needs a presentation receipt.
                if (pending.Count == 0) pending.UnionWith(groups.Values);
                submitted = update.Receipt;
                var batch = new Presentation(update with { Tiles = null }, pending.Count);
                foreach (var group in pending) group.Submit(batch);
            }
            else
            {
                foreach (var group in groups.Values)
                {
                    group.Clear(message is ClearStroke.ReplacedByViewport);
                    spare.Push(group);
                }
                groups.Clear();
                pending.Clear();
                submitted = null;
            }
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            Ready = true;
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            Ready = false;
            Send(ClearStroke.Invalidate);
            base.OnDetachedFromVisualTree(e);
        }

        private sealed class Presentation(StrokePreviewUpdate update, int remaining)
        {
            public StrokePreviewUpdate Update => update;
            public bool Arrive() => Interlocked.Decrement(ref remaining) == 0;
        }

        private sealed class TileGroup : Control
        {
            private readonly Dictionary<SKPointI, StrokePreviewTile> tiles = [];
            private Presentation? latest;
            private SKRect extent;
            // Only the render thread reads or advances this receipt.
            private long drawnOrder = -1;

            public void Replace(SKPointI key, StrokePreviewTile tile)
            {
                if (tiles.Remove(key, out var old)) old.Image.Release();
                tiles.Add(key, tile);
                extent = extent.IsEmpty ? tile.Bounds : SKRect.Union(extent, tile.Bounds);
            }

            public void Clear(bool replacing)
            {
                foreach (var tile in tiles.Values) tile.Image.Release();
                tiles.Clear();
                extent = default;
                latest = null;
                if (replacing) Dispatcher.Post(InvalidateVisual, DispatcherPriority.Render);
                else InvalidateVisual();
            }

            public void Submit(Presentation batch)
            {
                latest = batch;
                InvalidateVisual();
            }

            public override void Render(Avalonia.Media.DrawingContext context)
            {
                if (latest is not { } batch) return;
                var update = batch.Update;
#if CANVAS_PERFORMANCE
                if (update.Receipt.Owner.TryGetTarget(out var source))
                    source.TraceStrokeFrame?.Invoke("recorded", update.Receipt.Frame.Version);
#endif
                var recorded = tiles.Values.ToArray();
                foreach (var tile in recorded) tile.Image.Retain();
                var visible = SKRect.Intersect(update.Frame.Screen, SKRect.Create((float)Bounds.Width, (float)Bounds.Height));
                var dirty = SKRect.Intersect(extent, visible);
                var bounds = new Rect(extent.Left, extent.Top, extent.Width, extent.Height).Inflate(2 / update.Frame.Scaling);
                context.Custom(new DrawOperation(bounds.Intersect(new Rect(Bounds.Size)),
                    (canvas, _) => Draw(canvas, recorded, batch, dirty),
                    () => { foreach (var tile in recorded) tile.Image.Release(); }));
            }

            private void Draw(SKCanvas canvas, StrokePreviewTile[] recorded, Presentation batch, SKRect dirty)
            {
                var update = batch.Update;
                var frame = update.Frame;
                var shown = update.Receipt;
                if (!shown.Owner.TryGetTarget(out var owner) || Volatile.Read(ref owner.frameEpoch) != shown.Frame.Epoch ||
                    Volatile.Read(ref owner.strokePreviewGeneration) != shown.Generation) return;
                canvas.Save();
                canvas.ClipRect(frame.Screen);
                var sampling = new SKSamplingOptions(frame.Nearest ? SKFilterMode.Nearest : SKFilterMode.Linear);
                using var shader = CheckerShader(frame.Screen);
                using var checker = new SKPaint { Shader = shader };
                var clip = canvas.LocalClipBounds;
                foreach (var tile in recorded)
                {
                    if (!clip.IntersectsWith(tile.Bounds)) continue;
                    canvas.Save();
                    canvas.ClipRect(tile.Bounds);
                    var opaque = tile.Image.OpaqueImage(tile.Image.Pixels.Info.Size);
                    if (opaque == null) canvas.DrawRect(tile.Bounds, checker);
                    canvas.Translate(frame.Target.Left, frame.Target.Top);
                    canvas.Scale(frame.PixelSize);
                    canvas.DrawImage(opaque ?? tile.Image.Image, tile.Pixels.Left, tile.Pixels.Top, sampling);
                    canvas.Restore();
                }
                canvas.Restore();
                if (shown.Frame.Order <= drawnOrder) return;
                if (!dirty.IsEmpty && !clip.Contains(dirty))
                {
                    owner.Dispatcher.Post(() =>
                    {
                        if (ReferenceEquals(latest, batch)) InvalidateVisual();
                    }, DispatcherPriority.Render);
                    return;
                }
                drawnOrder = shown.Frame.Order;
                if (!batch.Arrive()) return;
                owner.RecordPresentedFrame(shown.Frame);
                Volatile.Write(ref owner.presentedStroke, shown);
#if CANVAS_PERFORMANCE
                CanvasPerformanceTrace.FrameCompleted();
#endif
            }
        }
    }

    private static void ReturnStrokeTile(SKBitmap tile)
    {
        lock (freeStrokeTiles)
        {
            if (freeTileCount < 256)
            {
                var key = (tile.Width, tile.Height);
                if (!freeStrokeTiles.TryGetValue(key, out var stack)) freeStrokeTiles.Add(key, stack = new());
                stack.Push(tile);
                freeTileCount++;
                return;
            }
        }
        tile.Dispose();
    }
}
