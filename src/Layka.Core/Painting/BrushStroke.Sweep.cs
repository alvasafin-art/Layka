using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Painting;

public sealed partial record BrushSettings
{
    // Procedural tips sweep a continuous path. Explicitly spaced stamps, wet paint
    // and textured or rotating nibs retain their individual deposition events.
    public bool? StampMode { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool SeparateStamps => StampMode == true || !SupportsSweep;
    internal bool Sweeps => !SeparateStamps;
    internal bool VaryingFlow => PressureFlow || SpeedFlow != 0;
    internal bool SampleDynamics => VaryingFlow || SpeedSize != 0 || TiltSize != 0;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool SupportsSweep => Tip == null && Grain == null && Secondary == null &&
        Pickup == 0 && Dilution == 0 && Depletion == 0 && Scatter == 0 && SizeJitter == 0 &&
        Orientation == BrushOrientation.Fixed && RotationJitter == 0;
}

// Distance is relative to the nominal radius. The shoulder is a generalized
// Gaussian. Its half-width and exponent describe the whole family, including
// elliptical tips. Truncate and renormalize below 1/1000 opacity.
internal sealed class RadialProfile
{
    private const double Half = .75, Support = 1.75, Power = 2.8;
    private const int Steps = 8192;
    internal static double SupportRadius(double h) => Support + (1 - Support) * Math.Clamp(h, 0, 1);
    internal static double HalfWidth(double h) => Half + (1 - Half) * Math.Clamp(h, 0, 1);
    internal readonly float Extent;
    internal readonly float[] Samples = new float[Steps + 1];
    internal readonly float Scale;

    internal RadialProfile(float hardness)
    {
        Extent = (float)SupportRadius(hardness);
        Scale = Steps / (Extent * Extent);
        static double Weight(double x) => Math.Pow(2, -Math.Pow(x / Half, Power));
        var tail = Weight(Support);
        for (var i = 0; i < Steps; i++)
        {
            var r = Math.Sqrt(i / (double)Scale);
            Samples[i] = r <= hardness ? 1 : (float)((Weight((r - hardness) / (1 - hardness)) - tail) / (1 - tail));
        }
    }

    // One immutable table per active hardness on each input thread. Pressure,
    // radius and colour don't affect it. Bound the cache even for scripted input.
    private static readonly RadialProfile Soft = new(0);
    private static readonly RadialProfile Hard = new(1);
    [ThreadStatic] private static (float Hardness, RadialProfile Profile)? recent;
    internal static RadialProfile For(float hardness)
    {
        if (hardness == 0) return Soft;
        if (hardness == 1) return Hard;
        if (recent is { } cached && cached.Hardness == hardness) return cached.Profile;
        var result = new RadialProfile(hardness);
        recent = (hardness, result);
        return result;
    }

    internal float At(float distanceSquared)
    {
        var index = distanceSquared * Scale;
        if (index >= Steps) return 0;
        var i = (int)index;
        return Samples[i] + (Samples[i + 1] - Samples[i]) * (index - i);
    }
}

public sealed unsafe partial class BrushStroke
{
    private readonly RadialProfile? profile;
    private float lastFlow;
    private bool computingCoverage;
    private readonly Dictionary<int, SKRectI> pendingRows = [];
    internal bool CanSweep => profile != null && settings.Sweeps;

    // Charge each optical integration to the batch rather than assuming that
    // a pressure-sensitive stroke always needs a separate dispatcher turn.
    internal bool FitsFrame(ReadOnlySpan<BrushSample> samples)
    {
        if (last is not { } start || samples.Length > 32 || settings.SpeedSize != 0 ||
            settings.SpeedFlow != 0 || settings.TiltSize != 0 ||
            ellipse != null || DocumentClip != null || Selection != null || LockTransparency ||
            Working.ColorType != SKColorType.Rgba8888 || !WideTip(radius) ||
            !System.Runtime.Intrinsics.X86.Avx2.IsSupported) return false;
        var bounds = new SKRect(start.X, start.Y, start.X, start.Y);
        var widest = radius;
        var varying = settings.VaryingFlow || lastFlow < 1;
        foreach (var sample in samples)
        {
            var size = RadiusFor(sample.Pressure);
            if (!WideTip(size)) return false;
            widest = Math.Max(size, widest);
            varying |= size != radius;
            var p = sample.Position;
            bounds = new(Math.Min(p.X, bounds.Left), Math.Min(p.Y, bounds.Top),
                Math.Max(p.X, bounds.Right), Math.Max(p.Y, bounds.Bottom));
        }
        var extent = widest * profile!.Extent + 1;
        var area = (bounds.Width + 2 * extent) * (bounds.Height + 2 * extent);
        // Keep the whole pressure range of a large nib on the worker. A
        // lighter touch should not change where the next packet runs.
        var diameter = 2 * (fullRadius * profile.Extent + 1);
        if (varying && diameter * diameter >= ParallelBrushPixels) return false;
        return bounds.Width <= Math.Max(StrokeCoverage.TileSize, extent) &&
            bounds.Height <= Math.Max(StrokeCoverage.TileSize, extent) &&
            area * (varying ? samples.Length : 1) <= 1_000_000;
    }

    internal SKRectI CalculateCoverage(BrushSample[] samples)
    {
        computingCoverage = true;
        try { return SweepPath(samples); }
        finally { computingCoverage = false; }
    }

    internal void ApplyCoverage(SKRectI area)
    {
        if (area.IsEmpty) return;
        var parts = pendingRows.Values.ToArray();
        pendingRows.Clear();
        foreach (var part in parts)
        {
            PrepareArea?.Invoke(part);
            LayerPixelStorage.Changed(Working, part);
            TrackDamage?.Invoke(part);
        }
        if (BrushBands(area) == 1)
            foreach (var part in parts) RecomputeBand(part);
        else Parallel.ForEach(parts, RecomputeBand);
        FinishDamage(area);
    }

    private SKRectI SweepPath(ReadOnlySpan<BrushSample> samples)
    {
        var dirty = SKRectI.Empty;
        for (int i = 0; i < samples.Length; i++)
        {
            var offset = i;
            // A directed straight span of constant pressure has one exact swept
            // footprint. Preserve every corner, reversal and pressure change.
            if (!settings.SampleDynamics && last is { } start && radius == RadiusFor(samples[i].Pressure))
            {
                var axis = samples[i].Position - start;
                while (i + 1 < samples.Length && samples[i + 1].Pressure == samples[i].Pressure)
                {
                    var step = samples[i + 1].Position - samples[i].Position;
                    if ((double)axis.X * step.Y != (double)axis.Y * step.X ||
                        (double)axis.X * step.X + (double)axis.Y * step.Y <= 0) break;
                    i++;
                }
            }
            if (settings.SpeedSize == 0 && settings.TiltSize == 0 && settings.SpeedFlow == 0 && i == offset && samples.Length - i > 1)
            {
                // Bound the work per tile and keep short curved runs local.
                var run = samples.Slice(i, Math.Min(32, samples.Length - i));
                if (TrySweepRun(run, out var swept, out var consumed))
                {
                    dirty = Geometry.Union(dirty, swept);
                    i += consumed - 1;
                    continue;
                }
            }
            dirty = Geometry.Union(dirty, AddPoint(samples[i], null));
        }
        return dirty;
    }

    // A tile entirely ahead of a run sees a monotonically rising mask:
    // only its start and end caps matter. A tile behind sees no deposit.
    // Straddling tiles retain the exact segment projections, including turns.
    private enum Projection { General, Forward, Tail, Empty }

    private readonly record struct Segment(SKPoint A, SKPoint B, float Start, float End, float StartFlow = 1, float EndFlow = 1)
    {
        internal SKPoint Delta => B - A;

        // The derivative of normalized distance has a linear numerator
        // along the segment. Bound it at each end over the whole tile.
        internal Projection Classify(int left, int top, int right, int bottom, float support, bool trailing)
        {
            var d = Delta;
            var dr = End - Start;
            var reach = Math.Max(Start, End);
            if (trailing)
            {
                // Distance between the tile and the bounding box of the centreline.
                // Include the antialias rim, even for a completely hard tip.
                var gapX = Math.Max(0, Math.Max(Math.Min(A.X, B.X) - right, left - Math.Max(A.X, B.X)));
                var gapY = Math.Max(0, Math.Max(Math.Min(A.Y, B.Y) - bottom, top - Math.Max(A.Y, B.Y)));
                var outer = reach * support + 1;
                if (gapX * gapX + gapY * gapY > outer * outer) return Projection.Empty;
            }
            var x = d.X > 0 ? left : right;
            var y = d.Y > 0 ? top : bottom;
            var near = (x - B.X) * d.X + (y - B.Y) * d.Y;
            var far = (left + right - x - A.X) * d.X + (top + bottom - y - A.Y) * d.Y;
            if (dr != 0)
            {
                static float MaxDistance(float a, float b, int lo, int hi) =>
                    Math.Max(Math.Max(a, b) - lo, hi - Math.Min(a, b));
                var mx = MaxDistance(A.X, B.X, left, right);
                var my = MaxDistance(A.Y, B.Y, top, bottom);
                var shift = (mx * mx + my * my) * (dr / Math.Min(Start, End));
                if (dr < 0) near += shift;
                else far += shift;
            }
            // A partial-flow tail extends at most one radius beyond the
            // closest approach. A rising feed can still affect the rear cap.
            if (near >= 0 && EndFlow >= StartFlow) return Projection.Forward;
            if (EndFlow > StartFlow || far > 0) return Projection.General;
            return !trailing || far * far > reach * reach * (d.X * d.X + d.Y * d.Y)
                ? Projection.Empty : Projection.Tail;
        }
    }

    private bool WideTip(float r) => r > 2 && (hardness >= .995f || r * (1 - hardness) >= 1);

    private bool TrySweepRun(ReadOnlySpan<BrushSample> samples, out SKRectI dirty, out int consumed)
    {
        consumed = 0;
        dirty = default;
        if (samples.Length < 2 || last is not { } start || lastFlow == 0 || ellipse != null ||
            (lastFlow < 1 || settings.VaryingFlow) && opticalDepth == null ||
            DocumentClip != null || !WideTip(radius) ||
            !System.Runtime.Intrinsics.X86.Avx2.IsSupported) return false;
        var min = start;
        var max = start;
        var previous = start;
        var extent = profile!.Extent * radius + 1;
        var size = radius;
        var feed = lastFlow;
        var segments = new Segment[samples.Length];
        int count = 0;
        foreach (var sample in samples)
        {
            var pressure = Math.Clamp(sample.Pressure, 0, 1);
            var next = RadiusFor(pressure);
            var flow = FlowAt(pressure);
            if (!WideTip(next)) break;
            var p = sample.Position;
            var lo = new SKPoint(Math.Min(min.X, p.X), Math.Min(min.Y, p.Y));
            var hi = new SKPoint(Math.Max(max.X, p.X), Math.Max(max.Y, p.Y));
            var spanLimit = Math.Max(StrokeCoverage.TileSize, extent);
            if (hi.X - lo.X > spanLimit || hi.Y - lo.Y > spanLimit) break;
            consumed++;
            if (p == previous)
            {
                if (size != next || feed < 1 || flow != feed) return false;
                continue;
            }
            extent = Math.Max(extent, profile.Extent * next + 1);
            segments[count++] = new(previous, p, size, next, feed, flow);
            feed = flow;
            size = next;
            min = lo;
            max = hi;
            previous = p;
        }
        // Long movements use the scanline clip in Sweep instead.
        if (count < 2) return false;
        var bounds = Geometry.Intersect(Geometry.RoundOut(new(min.X - extent, min.Y - extent, max.X + extent, max.Y + extent)),
            new SKRectI(0, 0, width, height));
        radius = size;
        lastFlow = feed;
        last = previous;
        dabPressure = Math.Clamp(samples[consumed - 1].Pressure, 0, 1);
        if (bounds.IsEmpty) return true;
        const int side = StrokeCoverage.TileSize;
        var rows = (bounds.Bottom - 1) / side - bounds.Top / side + 1;
        // Each optical tile owns its depth and coverage. A pen stroke often
        // spans only two or three tile rows, so distribute across both axes.
        var columns = opticalDepth == null ? 1 : (bounds.Right - 1) / side - bounds.Left / side + 1;
        var damage = new SKRectI[rows * columns];
        if (!computingCoverage) PrepareArea?.Invoke(bounds);

        void Render(int index)
        {
            var area = Band(bounds, index / columns, rows);
            var changed = SKRectI.Empty;
            var left = (bounds.Left / side + index % columns) * side;
            var stop = columns == 1 ? bounds.Right : Math.Min(bounds.Right, left + side);
            for (var x = left; x < stop; x += side)
            {
                var right = Math.Min(x + side, width);
                var first = right;
                var end = x;
                var run = -1;
                var depth = DepthTile(x, area.Top);
                for (int i = 0; i <= count; i++)
                {
                    var s = i < count ? segments[i] : default;
                    var projection = i < count
                        ? s.Classify(x, area.Top, right, area.Bottom, profile.Extent, depth != null)
                        : Projection.Empty;
                    // For partial flow a receding edge still deposits paint.
                    // Only skip the inner projections entirely in the forward half-plane.
                    if (projection == Projection.Forward)
                    {
                        if (run < 0) run = i;
                        continue;
                    }
                    if (run >= 0)
                    {
                        var a = segments[run];
                        var b = segments[i - 1];
                        var span = new Segment(a.A, b.B, a.Start, b.End, a.StartFlow, b.EndFlow);
                        SweepTile(x, area, ref first, ref end, span, depth, Projection.Forward);
                        run = -1;
                    }
                    if (i == count) break;
                    if (projection == Projection.Empty) continue;
                    SweepTile(x, area, ref first, ref end, s, depth, projection);
                }
                if (depth != null)
                    for (var y = area.Top; y < area.Bottom; y++)
                        ResolveDepth(coverage.WritableRowSegment(x, y, side), x, y, depth, ref first, ref end);
                if (first < right && end > first)
                    changed = Geometry.Union(changed, new SKRectI(first, area.Top, Math.Min(right, end), area.Bottom));
            }
            if (!computingCoverage && !changed.IsEmpty) RecomputeBand(changed);
            damage[index] = changed;
        }
        // At partial flow each pass integrates exposure. Account for the
        // complete input batch when deciding whether to parallelize tile rows.
        var passes = opticalDepth == null ? 1 : count;
        if (damage.Length == 1 || (long)bounds.Width * bounds.Height * passes < ParallelBrushPixels)
            for (int i = 0; i < damage.Length; i++) Render(i);
        else Parallel.For(0, damage.Length, Render);
        dirty = RecordDamage(damage);
        return true;
    }

    // Optical depth is additive. Quantize endpoints, not per-event differences,
    // so splitting a low-flow pass cannot accumulate rounding error.
    private const int DepthScale = 1 << 20;
    private int[]?[]? opticalDepth;
    private float[]? depthProfile;
    private static class DepthOpacity
    {
        // Interpolation error below one hundredth of a 16-bit alpha unit.
        internal const int Scale = 1024;
        internal static readonly float[] Values = Enumerable.Range(0, 20 * Scale + 1)
            .Select(i => (float)(ushort.MaxValue * (1 - Math.Exp(-(double)i / Scale)))).ToArray();
    }
    private int[]? DepthTile(int x, int y)
    {
        if (opticalDepth == null) return null;
        var columns = (width + 63) / 64;
        return opticalDepth[(y >> 6) * columns + (x >> 6)] ??= new int[4096];
    }
    private static int Depth(float alpha) => (int)MathF.Round(-MathF.Log(Math.Max(1e-8f, 1f - alpha)) * DepthScale);

    // The footprint moves along the segment in tip space. The closest point
    // minimizes |p-t*v|² / (r+t*dr)², also for a pressure taper. Only rising
    // coverage deposits paint. Dividing out the start cap makes a straight
    // segment independent of subdivision while a return pass still builds up.
    private SKRectI Sweep(SKPoint from, SKPoint to, float startRadius, float startFlow, float endFlow)
    {
        var shape = profile!;
        var dx = to.X - from.X;
        var dy = to.Y - from.Y;
        if (ellipse is { } oval) oval.Project(dx, dy, out dx, out dy);
        var length2 = dx * dx + dy * dy;
        var dr = radius - startRadius;
        var df = endFlow - startFlow;
        var extent = shape.Extent * Math.Max(radius, startRadius);
        var ex = extent * (ellipse?.ExtentX ?? 1) + 1;
        var ey = extent * (ellipse?.ExtentY ?? 1) + 1;
        var bounds = Geometry.Intersect(Geometry.RoundOut(new SKRect(Math.Min(from.X, to.X) - ex, Math.Min(from.Y, to.Y) - ey,
            Math.Max(from.X, to.X) + ex, Math.Max(from.Y, to.Y) + ey)), new SKRectI(0, 0, width, height));
        if (DocumentClip is { } clip && selectionTranslationOnly)
        {
            clip.Offset(-(int)MathF.Floor(ToDocument.TransX + .5f), -(int)MathF.Floor(ToDocument.TransY + .5f));
            bounds = Geometry.Intersect(bounds, clip);
        }
        if (bounds.IsEmpty || startFlow == 0 && endFlow == 0) return SKRectI.Empty;
        if (!computingCoverage) PrepareArea?.Invoke(bounds);
        var bands = (bounds.Bottom - 1) / StrokeCoverage.TileSize - bounds.Top / StrokeCoverage.TileSize + 1;
        var damage = new SKRectI[bands];
        var invLength2 = length2 > 0 ? 1 / length2 : 0;

        var same = dr == 0 && df == 0;
        var hard = hardness >= .995f;
        var narrow = Math.Min(startRadius, radius) * settings.TipRoundness <= 2;
        var partial = endFlow < 1 || settings.VaryingFlow;
        var vector = System.Runtime.Intrinsics.X86.Avx2.IsSupported && ellipse == null && !HasMappedClip &&
            WideTip(Math.Min(startRadius, radius));
        var segment = new Segment(from, to, startRadius, radius, startFlow, endFlow);
        var columns = (width + 63) / 64;
        if (partial)
        {
            opticalDepth ??= new int[columns * ((height + 63) / 64)][];
            // Store optical depth at the radial knots once per fixed-flow stroke.
            // The hard rim indexes the same table by linear coverage.
            if (!settings.VaryingFlow && depthProfile == null && System.Runtime.Intrinsics.X86.Avx2.IsSupported && ellipse == null)
            {
                depthProfile = new float[shape.Samples.Length];
                for (int i = 0; i < depthProfile.Length; i++)
                    depthProfile[i] = Depth(endFlow * (hard ? (float)i / (depthProfile.Length - 1) : shape.Samples[i]));
            }
        }
        var length = MathF.Sqrt(length2);
        var unitX = length > 0 ? dx / length : 0;
        var unitY = length > 0 ? dy / length : 0;

        float Weight(float u, float v, float size) => ProjectedOvalCoverage(ellipse, u, v, size);

        void Render(int band)
        {
            var area = Band(bounds, band, bands);
            var changed = SKRectI.Empty;
            for (var y = area.Top; y < area.Bottom; y++)
            {
                var left = area.Left;
                var right = area.Right;
                var py = y + .5f - from.Y;
                // Clip long diagonals to the strip intersecting this scanline.
                if (Math.Abs(to.Y - from.Y) > ey)
                {
                    var slope = (to.X - from.X) / (to.Y - from.Y);
                    var center = from.X + py * slope;
                    var span = ex + Math.Abs(slope) * ey;
                    left = Math.Max(left, (int)MathF.Floor(center - span));
                    right = Math.Min(right, (int)MathF.Ceiling(center + span));
                }
                // The receding half-plane carries no new paint at full flow.
                if (same && !partial && ellipse == null && length2 > 0)
                {
                    if (dx == 0 && py * dy <= 0) continue;
                    if (dx != 0)
                    {
                        var boundary = Math.Clamp(from.X - py * dy / dx, left, Math.Max(left, right));
                        if (dx > 0) left = Math.Max(left, (int)MathF.Floor(boundary));
                        else right = Math.Min(right, (int)MathF.Ceiling(boundary));
                    }
                }
                if (left >= right) continue;
                var first = right;
                var lastX = left;
                for (var x = left; x < right;)
                {
                    var end = Math.Min(right, (x | (StrokeCoverage.TileSize - 1)) + 1);
                    var row = coverage.WritableRowSegment(x, y, end - x);
                    var depth = DepthTile(x, y);
                    if (vector && row.Length >= 8)
                    {
                        var n = row.Length & ~7;
                        SweepVector(row[..n], x, y, ref first, ref lastX, segment, depth, length2 == 0 ? Projection.Forward : Projection.General);
                        x += n;
                        row = row[n..];
                    }
                    for (int i = 0; x < end; x++, i++)
                    {
                        var old = row[i];
                        if (old == ushort.MaxValue) continue;
                        var u = x + .5f - from.X;
                        var v = py;
                        if (ellipse is { } e) e.Project(u, v, out u, out v);
                        var dot = u * dx + v * dy;
                        if (same && length2 > 0 && dot <= 0 && (!partial || dot <= -radius * length)) continue;
                        var t = Math.Clamp(dot * invLength2, 0, 1);
                        if (dr != 0)
                        {
                            var denom = startRadius * length2 + dr * dot;
                            t = denom > 0 ? Math.Clamp((startRadius * dot + dr * (u * u + v * v)) / denom, 0, 1) : 0;
                        }
                        var peak = Weight(u - t * dx, v - t * dy, startRadius + t * dr) * (startFlow + t * df);
                        if (!same) peak = Math.Max(peak, Weight(u - dx, v - dy, radius) * endFlow);
                        if (peak <= 0 && (!partial || dot >= 0) || HasMappedClip && !InsideMappedClip(x, y)) continue;
                        var next = (int)MathF.Round(peak * ushort.MaxValue);
                        if (depth != null)
                        {
                            // A half-diameter of travel after closest approach adds
                            // exposure in proportion to the remaining flow headroom.
                            var rise = length > 0 && same && dot <= 0 ? 0 : Depth(peak);
                            if (length > 0 && rise > 0) rise -= Depth(Weight(u, v, startRadius) * startFlow);
                            var deposit = Math.Max(0, rise);
                            if (length > 0 && dot < length2)
                            {
                                var along = u * unitX + v * unitY;
                                var across = v * unitX - u * unitY;
                                // Evaluate the chord at the centreline crossing.
                                // Its radius and feed vary continuously with the pen.
                                var phase = Math.Clamp(along / length, 0, 1);
                                var r = startRadius + dr * phase;
                                var feed = startFlow + df * phase;
                                var dose = .5f * feed * (1 - feed) * Weight(across, 0, r) * DepthScale;
                                var edge = shape.Extent * r;
                                var chord = Math.Min(r, MathF.Sqrt(Math.Max(0, edge * edge - across * across)));
                                deposit += (int)MathF.Round(dose * (Math.Clamp(length - along, 0, chord) / r))
                                    - (int)MathF.Round(dose * (Math.Clamp(-along, 0, chord) / r));
                            }
                            if (deposit <= 0) continue;
                            ref var total = ref depth[(y & 63) * 64 + (x & 63)];
                            total = Math.Min(20 * DepthScale, total + deposit);
                            var position = total * (DepthOpacity.Scale / (float)DepthScale);
                            var values = DepthOpacity.Values;
                            var k = Math.Min((int)position, values.Length - 2);
                            next = (int)MathF.Round(values[k] + (values[k + 1] - values[k]) * (position - k));
                        }
                        else if (old != 0)
                        {
                            var initial = same && !hard && !narrow && radius * (1 - hardness) >= 1
                                ? shape.At((u * u + v * v) / (startRadius * startRadius)) : Weight(u, v, startRadius);
                            var prior = (int)MathF.Round(initial * startFlow * ushort.MaxValue);
                            if (next <= old && old <= prior) continue;
                            if (old > prior)
                                next = old + (int)MathF.Round((ushort.MaxValue - old) * (float)Math.Max(0, next - prior) / (ushort.MaxValue - prior));
                        }
                        if (next <= old) continue;
                        row[i] = (ushort)Math.Min(ushort.MaxValue, next);
                        first = Math.Min(first, x);
                        lastX = x + 1;
                    }
                }
                if (lastX > first) changed = Geometry.Union(changed, new SKRectI(first, y, lastX, y + 1));
            }
            if (!computingCoverage && !changed.IsEmpty) RecomputeBand(changed);
            damage[band] = changed;
        }
        if (BrushBands(bounds) == 1)
            for (var i = 0; i < bands; i++) Render(i);
        else Parallel.For(0, bands, Render);
        return RecordDamage(damage);
    }

    private SKRectI RecordDamage(SKRectI[] damage)
    {
        var dirty = SKRectI.Empty;
        foreach (var part in damage)
        {
            if (part.IsEmpty) continue;
            if (computingCoverage)
            {
                var row = part.Top / StrokeCoverage.TileSize;
                pendingRows[row] = Geometry.Union(pendingRows.GetValueOrDefault(row), part);
            }
            else
            {
                LayerPixelStorage.Changed(Working, part);
                TrackDamage?.Invoke(part);
            }
            dirty = Geometry.Union(dirty, part);
        }
        return dirty;
    }
}
