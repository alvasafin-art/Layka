using System.Buffers;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Editing;

public sealed partial class EditorSession
{
    private StrokeFramePixels? strokeFramePixels;
    private bool canvasPropertyEdit;
    private CommittedStrokeEffect? committedStrokeEffect;

    internal sealed record CommittedStrokeEffect(Guid LayerId, SKBitmap Pixels, SKMatrix Matrix, LayerEffectsRenderer.StrokeBase Basis);

    /// <summary>Starts a preview whose edits replace properties and share immutable pixel planes.</summary>
    public void BeginCanvasPropertyEdit(string name)
    {
        Begin(name);
        canvasPropertyEdit = !IsInTransaction;
    }

    public bool CanCaptureCanvasRenderFrame => CanCaptureCanvasFrame ||
        (strokeFramePixels != null && transactionDepth == 0 || canvasPropertyEdit && IsInteracting) &&
        mockupViewport == null && fontSample == null && !IsEditingText;

    /// <summary>Captures render metadata and the source damage since the last stroke capture.</summary>
    public CanvasFrameCapture? CaptureCanvasRenderFrame(RenderView? viewport = null, SKRectI[]? regions = null,
        ColorManagement.RgbProfile? display = null)
    {
        if (!CanCaptureCanvasRenderFrame) return null;
        var snapshot = CaptureCanvasFrameState();
        if (strokeFramePixels is not { } pixels || stroke is not { } current || strokeLayer is not { } owner)
        {
            var effect = committedStrokeEffect;
            committedStrokeEffect = null;
            return new(snapshot, null, null, effect);
        }

        var layer = snapshot.document.Find(owner.Id);
        var alpha = EditingAlphaChannel;
        var filterMask = IsEditingSmartFilterMask;
        var mask = IsEditingMask;
        void SetPlane(SKBitmap bitmap)
        {
            if (alpha != null) snapshot.document.AlphaChannels[alpha] = bitmap;
            else if (filterMask) layer!.SmartFilterMask = bitmap;
            else if (mask) layer!.Mask = bitmap;
            else layer!.Pixels = bitmap;
        }

        // Never hand the live editor plane to the worker.
        SetPlane(pixels.Original);
        snapshot.strokeLayer = layer;
        snapshot.strokeMode = strokeMode;
        current.TrackDamage ??= pixels.Damage;
        // On the native grid the raster is already the final composite. Freeze
        // only the requested rows in viewport coordinates. No full-layer mirror
        // or live plane is exposed to the render worker.
        var all = viewport != null && regions is { Length: > 0 } ? regions.Aggregate(Geometry.Union) : SKRectI.Empty;
        if (viewport is { } view && regions != null && !all.IsEmpty && !IsEditingChannel && !mask && VisibleRgbChannels == RgbChannels.All &&
            document.SceneCamera == null && SoloLayerId == null && comparisonGroup == null &&
            document.Profile.Equals(display) && document.WorkingDepth == ColorDepth.Eight &&
            ReferenceEquals(owner.Pixels, current.Working) && document.Layers.Count == 1 &&
            ReferenceEquals(document.Layers[0], owner) && owner is { FilterSource: null, SceneDepth: null, SmartObject: null } &&
            DocumentRenderer.TryRasterSource(document, all, view, out var origin))
        {
            var local = pixels.CaptureViewport(current.Working, regions, new(origin.X - all.Left, origin.Y - all.Top));
            return local == null ? null : new(snapshot, local, null);
        }
        if (installingBrushCopy is { } pending && pixels.NeedsResync) pending.Ensure(current.Touched);
        var update = pixels.Capture(current.Working, current.Touched);
        return update == null ? null : new(snapshot, update, SetPlane);
    }

    /// <summary>Single-consumer frame capture. Prepare on the worker and release after rendering.</summary>
    public sealed class CanvasFrameCapture : IDisposable
    {
        private readonly StrokeFramePixels.Update? update;
        private readonly Action<SKBitmap>? setPlane;
        private readonly CommittedStrokeEffect? committedEffect;

        internal CanvasFrameCapture(EditorSession snapshot, StrokeFramePixels.Update? update, Action<SKBitmap>? setPlane,
            CommittedStrokeEffect? committedEffect = null)
        {
            Snapshot = snapshot;
            this.update = update;
            this.setPlane = setPlane;
            this.committedEffect = committedEffect;
        }

        public EditorSession Snapshot { get; }
        public bool IsStroke => update != null;
        public bool IsNativeViewport => update != null && setPlane == null;

        // After commit the immutable document is the source. Use the renderer's
        // own eligibility check before scheduling a copy on the caller's thread.
        public bool CanCopyRaster(RenderView view, SKRectI[] regions, ColorManagement.RgbProfile display) =>
            !IsStroke && committedEffect == null && Snapshot.CanUseRegularViewport &&
            Snapshot.document is { WorkingDepth: ColorDepth.Eight, SceneCamera: null } doc &&
            doc.Profile.Equals(display) && regions.Length != 0 &&
            DocumentRenderer.TryRasterSource(doc, regions.Aggregate(Geometry.Union), view, out _);
        internal long PatchedBytes => update?.PatchedBytes ?? 0;

        // A commit can end the stroke without replacing the Document.
        public bool IsCurrent(EditorSession source) => (update == null || ReferenceEquals(update.Owner, source.strokeFramePixels)) &&
            source.MatchesCanvasPresentation(Snapshot);
        // A worker that captured the final stroke prefix may still present that
        // preview after EndStroke released the editable stroke plane.
        public bool IsFinishedStrokeCurrent(EditorSession source) => update != null && source.IsStroking != true &&
            source.MatchesCanvasPresentation(Snapshot);

        public bool CopyNativeViewport(SKBitmap target)
        {
            if (update == null || setPlane != null) return false;
            update.CopyViewportTo(target);
            return true;
        }

        public void Prepare()
        {
            if (committedEffect is { } effect && Snapshot.document.Find(effect.LayerId) is { Mask: null } layer &&
                ReferenceEquals(layer.Pixels, effect.Pixels) && layer.Matrix == effect.Matrix)
                LayerEffectsRenderer.CacheStroke(layer, effect.Basis);
            if (update == null) return;
            if (setPlane == null) throw new InvalidOperationException("Use CopyNativeViewport for a viewport-only capture.");
            setPlane(update.Apply());
            Snapshot.strokeEffectGrid = update.Owner.EffectGrid;
        }

        public void Dispose()
        {
            update?.Dispose();
            committedEffect?.Basis.Dispose();
        }
    }

    // The worker owns the mirror. The editor only reads its own raster to pack
    // source damage at submission, even while the last frame is in composition.
    internal sealed class StrokeFramePixels(SKBitmap original, bool preferWorker)
    {
        private const int TileSide = 128;
        private readonly Dictionary<SKPointI, SKRectI> dirty = [];
        private SKBitmap? mirror;
        private int references = 1;
        private int leased, needsResync;

        internal bool NeedsResync => Volatile.Read(ref needsResync) != 0;
        internal bool HasCapture { get; private set; }
        internal bool PreferWorker { get; } = preferWorker;
        internal SKBitmap Original { get; } = original;
        internal LayerEffectsRenderer.PatchGrid EffectGrid { get; } = new();

        internal void Damage(SKRectI area)
        {
            area = SKRectI.Intersect(area, Original.Info.Rect);
            if (area.IsEmpty) return;
            for (var y = area.Top / TileSide; y <= (area.Bottom - 1) / TileSide; y++)
            for (var x = area.Left / TileSide; x <= (area.Right - 1) / TileSide; x++)
            {
                var key = new SKPointI(x, y);
                var part = SKRectI.Intersect(area, SKRectI.Create(x * TileSide, y * TileSide, TileSide, TileSide));
                dirty[key] = dirty.TryGetValue(key, out var earlier) ? Geometry.Union(earlier, part) : part;
            }
        }

        internal Update? CaptureViewport(SKBitmap working, SKRectI[] regions, SKPointI offset)
        {
            if (Interlocked.Exchange(ref leased, 1) != 0) return null;
            Interlocked.Increment(ref references);
            var update = new Update(this);
            try
            {
                foreach (var area in regions) update.Copy(working, area, offset);
                // A later zoom, effect or channel change can require the general
                // compositor again. Its mirror must then receive all stroke damage.
                dirty.Clear();
                Volatile.Write(ref needsResync, 1);
                return update;
            }
            catch { update.Dispose(); throw; }
        }

        internal Update? Capture(SKBitmap working, SKRectI touched)
        {
            if (Interlocked.Exchange(ref leased, 1) != 0) return null;
            Interlocked.Increment(ref references);
            var update = new Update(this);
            try
            {
                if (Interlocked.Exchange(ref needsResync, 0) != 0 || !HasCapture && !PreferWorker) Damage(touched);
                HasCapture = true;
                foreach (var area in dirty.Values) update.Copy(working, area);
                dirty.Clear();
                return update;
            }
            catch { update.Dispose(); throw; }
        }

        internal void Release()
        {
            if (Interlocked.Decrement(ref references) != 0) return;
            EffectGrid.Dispose();
            if (mirror == null) return;
            Pixels.SetLive(mirror, false);
            Pixels.InvalidateCaches(mirror);
            mirror.Dispose();
        }

        internal sealed class Update(StrokeFramePixels owner) : IDisposable
        {
            private readonly List<(SKRectI Area, byte[] Bytes)> patches = [];
            private bool applied, disposed;
            internal StrokeFramePixels Owner { get; } = owner;
            internal long PatchedBytes { get; private set; }

            internal void Copy(SKBitmap source, SKRectI area, SKPointI offset = default)
            {
                var rowBytes = area.Width * source.BytesPerPixel;
                var bytes = ArrayPool<byte>.Shared.Rent(rowBytes * area.Height);
                patches.Add((area, bytes));
                PatchedBytes += rowBytes * (long)area.Height;
                var input = source.GetPixelSpan();
                for (var y = 0; y < area.Height; y++)
                    input.Slice((area.Top + offset.Y + y) * source.RowBytes + (area.Left + offset.X) * source.BytesPerPixel, rowBytes)
                        .CopyTo(bytes.AsSpan(y * rowBytes, rowBytes));
            }

            internal void CopyViewportTo(SKBitmap target)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (target.ColorType != SKColorType.Rgba8888 || target.AlphaType != SKAlphaType.Premul)
                    throw new ArgumentException("Expected premultiplied RGBA pixels.", nameof(target));
                var output = target.GetPixelSpan();
                foreach (var (area, bytes) in patches)
                {
                    if (!target.Info.Rect.Contains(area)) throw new ArgumentOutOfRangeException(nameof(target));
                    var stride = area.Width * 4;
                    for (int y = 0; y < area.Height; y++)
                        bytes.AsSpan(y * stride, stride).CopyTo(output.Slice((area.Top + y) * target.RowBytes + area.Left * 4, stride));
                }
                applied = true;
                ReturnPatches();
            }

            internal SKBitmap Apply()
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                var target = Owner.mirror ??= LayerPixelStorage.CopyForStroke(Owner.Original);
                if (!applied && patches.Count != 0)
                {
                    var output = target.GetPixelSpan();
                    foreach (var (area, bytes) in patches)
                    {
                        var rowBytes = area.Width * target.BytesPerPixel;
                        for (var y = 0; y < area.Height; y++)
                            bytes.AsSpan(y * rowBytes, rowBytes)
                                .CopyTo(output.Slice((area.Top + y) * target.RowBytes + area.Left * target.BytesPerPixel, rowBytes));
                        Owner.EffectGrid.MarkDirty(area);
                    }
                    // Reset effects and image caches keyed by this plane before
                    // designating it live for the renderer's interactive sampling.
                    Pixels.SetLive(target, false);
                    Pixels.InvalidateCaches(target);
                }
                Pixels.SetLive(target, true);
                applied = true;
                ReturnPatches();
                return target;
            }

            private void ReturnPatches()
            {
                foreach (var (_, bytes) in patches) ArrayPool<byte>.Shared.Return(bytes);
                patches.Clear();
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                if (!applied) Volatile.Write(ref Owner.needsResync, 1);
                ReturnPatches();
                Volatile.Write(ref Owner.leased, 0);
                Owner.Release();
            }
        }
    }
}
