using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Layka.Painting;

public sealed unsafe partial class BrushStroke
{
    private bool CanVectorizeCoverage(bool buildsUp, float radius) =>
        Avx2.IsSupported && buildsUp && radius > 2 && radius * (1 - hardness) >= 1 && hardness < .995f;

    private static bool AccumulateHardInterior(Span<ushort> row, float flow, bool buildsUp, int saturated)
    {
        if (flow <= 0) return false;
        if (!buildsUp || flow == 1)
        {
            if (!row.ContainsAnyExcept(ushort.MaxValue)) return false;
            row.Fill(ushort.MaxValue);
            return true;
        }
        var changed = false;
        var offset = 0;
        if (Avx2.IsSupported && row.Length >= 8)
        {
            var full = Vector256.Create((float)ushort.MaxValue);
            var flowVector = Vector256.Create(flow);
            var limit = Vector256.Create(saturated);
            ref var start = ref MemoryMarshal.GetReference(row);
            for (; offset + 8 <= row.Length; offset += 8)
            {
                var previous = Avx2.ConvertToVector256Int32(Vector128.LoadUnsafe(ref start, (nuint)offset));
                var acts = Avx2.CompareGreaterThan(limit, previous);
                if (Avx.MoveMask(acts.AsSingle()) == 0) continue;
                var old = Avx.ConvertToVector256Single(previous);
                var next = Avx.ConvertToVector256Int32(Avx.RoundToNearestInteger(old + (full - old) * flowVector));
                next = Vector256.ConditionalSelect(acts, next, previous);
                // Any positive deposit must make progress even when its float value lies
                // below half a 16-bit step, or a nearly full row would stick forever.
                next = Avx2.Subtract(next, Avx2.And(Avx2.CompareEqual(previous, next), acts));
                if (Avx.MoveMask(Avx2.CompareEqual(previous, next).AsSingle()) == 255) continue;
                Sse41.PackUnsignedSaturate(next.GetLower(), next.GetUpper()).StoreUnsafe(ref start, (nuint)offset);
                changed = true;
            }
        }
        for (; offset < row.Length; offset++)
        {
            var old = row[offset];
            if (old >= saturated) continue;
            var accumulated = old + (ushort.MaxValue - old) * flow;
            var next = (ushort)MathF.Round(accumulated);
            if (accumulated > old && next == old) next = (ushort)(old + 1);
            if (next == old) continue;
            row[offset] = next;
            changed = true;
        }
        return changed;
    }

    // The wide soft dab has the same lookup, edge coverage and ties-to-even rounding
    // as CoverageAt and AccumulateBand. Thin antialiased rims stay on their scalar path.
    private bool AccumulateVectors(Span<ushort> row, int left, float centerX, float dy, float radius, float flow, int saturated, out int offset)
    {
        var lane = Vector256.Create(0f, 1, 2, 3, 4, 5, 6, 7);
        var zero = Vector256<float>.Zero;
        var one = Vector256.Create(1f);
        var half = Vector256.Create(.5f);
        var cx = Vector256.Create(centerX);
        var radiusVector = Vector256.Create(radius);
        var radiusSquared = Vector256.Create(radius * radius);
        var edgeStart = Vector256.Create((radius - .5f) * (radius - .5f));
        var support = radius * (profile?.Extent ?? 1);
        var edgeEnd = Vector256.Create((support + .5f) * (support + .5f));
        var dySquared = Vector256.Create(dy * dy);
        var steps = Vector256.Create((float)FalloffSteps);
        var lastIndex = Vector256.Create(FalloffSteps - 1);
        var flat = Vector256.Create((float)flatFalloffIndex);
        var saturation = Vector256.Create(saturated);
        var flowVector = Vector256.Create(flow);
        var full = Vector256.Create((float)ushort.MaxValue);
        var changed = false;
        ref var start = ref MemoryMarshal.GetReference(row);
        fixed (float* table = profile?.Samples ?? falloff)
        for (offset = 0; offset + 8 <= row.Length; offset += 8)
        {
            var previous = Avx2.ConvertToVector256Int32(Vector128.LoadUnsafe(ref start, (nuint)offset));
            if (Avx.MoveMask(Avx2.CompareEqual(Avx2.Min(previous, saturation), saturation).AsSingle()) == 255) continue;
            var dx = Vector256.Create((float)(left + offset)) + lane + half - cx;
            var squared = dx * dx + dySquared;
            var inside = Vector256.LessThan(squared, edgeEnd);
            if (Avx.MoveMask(inside) == 0) continue;

            var position = Avx.Min(steps, squared / radiusSquared * steps);
            var amount = one;
            if (profile != null)
                amount = Lookup(table, squared / radiusSquared * Vector256.Create(profile.Scale), Vector256.Create(profile.Samples.Length - 1));
            else if (Avx.MoveMask(Vector256.GreaterThan(position, flat)) != 0)
            {
                var index = Avx2.Min(lastIndex, Avx.ConvertToVector256Int32WithTruncation(position));
                var lower = Avx2.GatherVector256(table, index, 4);
                var upper = Avx2.GatherVector256(table + 1, index, 4);
                amount = lower + (upper - lower) * (position - Avx.ConvertToVector256Single(index));
            }
            var inRim = Vector256.GreaterThan(squared, edgeStart);
            if (profile == null && Avx.MoveMask(inRim) != 0)
            {
                var edge = Avx.Min(one, Avx.Max(zero, radiusVector - Avx.Sqrt(squared) + half));
                amount = Vector256.ConditionalSelect(inRim, amount * edge, amount);
                amount = Avx.And(amount, inside);
            }

            var old = Avx.ConvertToVector256Single(previous);
            var coverage = old + (full - old) * amount * flowVector;
            var next = Avx.ConvertToVector256Int32(Avx.RoundToNearestInteger(coverage));
            // Keep a positive source-over deposit moving near full coverage where the
            // exact increment is smaller than half a 16-bit step and would round back.
            var advancing = Avx.CompareGreaterThan(coverage, old).AsInt32();
            next = Avx2.Subtract(next, Avx2.And(Avx2.CompareEqual(previous, next), advancing));
            if (Avx.MoveMask(Avx2.CompareEqual(previous, next).AsSingle()) == 255) continue;

            Sse41.PackUnsignedSaturate(next.GetLower(), next.GetUpper()).StoreUnsafe(ref start, (nuint)offset);
            changed = true;
        }
        return changed;
    }

    // Blend in exactly the scalar operation order, including normalized
    // coverage and round-half-up for each premultiplied channel.
    private static void BlendVectors(ReadOnlySpan<ushort> row, byte* input, byte* output,
        float red, float green, float blue, float alpha, float opacity)
    {
        var ink = Vector256.Create(red, green, blue, alpha, red, green, blue, alpha);
        var order = Vector256.Create(0, 0, 0, 0, 1, 1, 1, 1);
        var step = Vector256.Create(2);
        ref var first = ref MemoryMarshal.GetReference(row);
        for (int i = 0; i < row.Length; i += 8)
        {
            var c = Avx2.ConvertToVector256Int32(Vector128.LoadUnsafe(ref first, (nuint)i));
            if (Avx.TestZ(c, c)) continue;
            var a = Avx.ConvertToVector256Single(c) / Vector256.Create(257f) / Vector256.Create(255f) * Vector256.Create(opacity);
            var pair = order;
            for (int j = 0; j < 8; j += 2, pair += step)
            {
                var weight = Avx2.PermuteVar8x32(a, pair);
                var values = Avx.ConvertToVector256Single(Avx2.ConvertToVector256Int32(input + 4 * (i + j)));
                var mixed = values * (Vector256.Create(1f) - weight) + ink * weight;
                var bytes = Avx.ConvertToVector256Int32WithTruncation(mixed + Vector256.Create(.5f));
                var words = Sse2.PackSignedSaturate(bytes.GetLower(), bytes.GetUpper());
                Sse2.StoreScalar((long*)(output + 4 * (i + j)), Sse2.PackUnsignedSaturate(words, words).AsInt64());
            }
        }
    }

    // When accumulating optical depth, the tile is the only writable state.
    // Set up the segment once and defer the coverage pass until all samples land.
    private void SweepTile(int x, SkiaSharp.SKRectI area, ref int first, ref int end, Segment s, int[]? depth, Projection projection)
    {
        const int side = StrokeCoverage.TileSize;
        if (depth != null)
        {
            SweepDynamic(default, x, area.Top, ref first, ref end, s, depth, projection, area.Bottom);
            return;
        }
        for (int y = area.Top; y < area.Bottom; y++)
            SweepVector(coverage.WritableRowSegment(x, y, side), x, y, ref first, ref end, s, null, projection);
    }

    // Uniform full flow only needs the two rounded endpoint masks.
    // Pressure tapers and partial flow use the more general projection below.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void SweepVector(Span<ushort> row, int left, int scanline, ref int firstX, ref int lastX, Segment s, int[]? depth, Projection projection)
    {
        if (depth != null || s.Start != s.End)
        {
            SweepDynamic(row, left, scanline, ref firstX, ref lastX, s, depth, projection, scanline + 1);
            return;
        }
        var endpoint = projection == Projection.Forward;
        var centerX = s.A.X;
        var y = scanline + .5f - s.A.Y;
        var vx = s.B.X - s.A.X;
        var vy = s.B.Y - s.A.Y;
        var inverseLength = endpoint ? 0 : 1 / (vx * vx + vy * vy);
        var size2 = s.End * s.End;
        var hard = hardness >= .995f;
        var profile = this.profile!;
        var zero = Vector256<float>.Zero;
        var one = Vector256.Create(1f);
        var full = Vector256.Create(65535f);
        var axis = Vector256.Create(0f, 1, 2, 3, 4, 5, 6, 7);
        var v = Vector256.Create(y);
        var dx = Vector256.Create(vx);
        var dy = Vector256.Create(vy);
        var r2 = Vector256.Create(size2);
        var edge = Vector256.Create(MathF.Sqrt(size2) + .5f);
        var scale = Vector256.Create(profile.Scale);
        var end = Vector256.Create(profile.Samples.Length - 1);
        ref var first = ref row[0];
        fixed (float* table = profile.Samples)
        for (var i = 0; i < row.Length; i += 8)
        {
            var u = Vector256.Create(left + i + .5f) + axis - Vector256.Create(centerX);
            var dot = u * dx + v * dy;
            if (inverseLength > 0 && Avx.MoveMask(Avx.CompareGreaterThan(dot, zero)) == 0) continue;
            var old = Avx.ConvertToVector256Single(Avx2.ConvertToVector256Int32(Vector128.LoadUnsafe(ref first, (nuint)i)));
            if (Avx.MoveMask(Avx.CompareEqual(old, full)) == 255) continue;
            var t = endpoint ? one : Avx.Min(one, Avx.Max(zero, dot * Vector256.Create(inverseLength)));
            var a = u - t * dx;
            var b = v - t * dy;
            var next = Mask(table, a * a + b * b, hard, edge, r2, scale, end);
            if (Avx.MoveMask(Avx.CompareGreaterThan(next, zero)) == 0) continue;
            if (Avx.MoveMask(Avx.CompareGreaterThan(old, zero)) != 0)
            {
                var prior = Mask(table, u * u + v * v, hard, edge, r2, scale, end);
                var overlap = Avx.CompareGreaterThan(old, prior);
                if (Avx.MoveMask(overlap) != 0)
                {
                    var gain = (full - old) * Avx.Max(zero, next - prior) / Avx.Max(one, full - prior);
                    next = Vector256.ConditionalSelect(overlap, old + Avx.RoundToNearestInteger(gain), next);
                }
                next = Avx.Max(old, next);
            }
            StoreChanges(ref first, i, left, old, next, ref firstX, ref lastX);
        }
    }

    private static void StoreChanges(ref ushort first, int i, int left, Vector256<float> old,
        Vector256<float> next, ref int firstX, ref int lastX)
    {
        var changes = (uint)Avx.MoveMask(Avx.CompareGreaterThan(next, old));
        if (changes == 0) return;
        firstX = Math.Min(firstX, left + i + System.Numerics.BitOperations.TrailingZeroCount(changes));
        lastX = Math.Max(lastX, left + i + 32 - System.Numerics.BitOperations.LeadingZeroCount(changes));
        var values = Avx.ConvertToVector256Int32(next);
        Sse41.PackUnsignedSaturate(values.GetLower(), values.GetUpper()).StoreUnsafe(ref first, (nuint)i);
    }

    private static Vector256<float> Mask(float* table, Vector256<float> squared, bool hard, Vector256<float> edge,
        Vector256<float> r2, Vector256<float> scale, Vector256<int> end)
    {
        Vector256<float> weight;
        if (hard)
            weight = Avx.Max(Vector256<float>.Zero, Avx.Min(Vector256.Create(1f), edge - Avx.Sqrt(squared)));
        else weight = Lookup(table, squared / r2 * scale, end);
        return Avx.RoundToNearestInteger(weight * Vector256.Create(65535f));
    }

    // Pressure changes the projected radius, while partial flow requires a
    // sum of optical depths. Both use the same swept distance as the scalar path.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void SweepDynamic(Span<ushort> row, int left, int top, ref int firstX, ref int lastX,
        Segment s, int[]? depth, Projection projection, int bottom)
    {
        var deferOpacity = row.IsEmpty;
        var columns = deferOpacity ? StrokeCoverage.TileSize : row.Length;
        var endpoint = projection == Projection.Forward;
        var d = s.Delta;
        var l2 = d.X * d.X + d.Y * d.Y;
        var length = MathF.Sqrt(l2);
        var dx = Vector256.Create(d.X);
        var dy = Vector256.Create(d.Y);
        var dr = Vector256.Create(s.End - s.Start);
        var r0 = Vector256.Create(s.Start);
        var lanes = Vector256.Create(.5f, 1.5f, 2.5f, 3.5f, 4.5f, 5.5f, 6.5f, 7.5f);
        var hard = hardness >= .995f;
        var zero = Vector256<float>.Zero;
        var one = Vector256.Create(1f);
        var full = Vector256.Create(65535f);
        var scale = Vector256.Create(profile!.Scale);
        var limit = Vector256.Create(profile.Samples.Length - 1);
        var flow = Vector256.Create(settings.VaryingFlow ? s.StartFlow : (float)Math.Clamp(settings.Flow, 0, 1));
        var df = Vector256.Create(s.EndFlow - s.StartFlow);
        var trailing = depth != null && !endpoint && length > 0;
        var ux = Vector256.Create(trailing ? d.X / length : 0);
        var uy = Vector256.Create(trailing ? d.Y / length : 0);
        var reach = Math.Max(s.Start, s.End) * profile.Extent + 1;
        var yMin = Math.Max(top, (int)MathF.Floor(Math.Min(s.A.Y, s.B.Y) - reach));
        var yMax = Math.Min(bottom, (int)MathF.Ceiling(Math.Max(s.A.Y, s.B.Y) + reach));
        var xMin = Math.Max(0, ((int)MathF.Floor(Math.Min(s.A.X, s.B.X) - reach) - left) & ~7);
        var xMax = Math.Min(columns, (int)MathF.Ceiling(Math.Max(s.A.X, s.B.X) + reach) - left);
        ref var first = ref MemoryMarshal.GetReference(row);
        fixed (float* weights = profile.Samples)
        fixed (float* doses = depthProfile)
        fixed (float* alpha = DepthOpacity.Values)
        for (int y = yMin; y < yMax; y++)
        for (int i = xMin; i < xMax; i += 8)
        {
            var v = Vector256.Create(y + .5f - s.A.Y);
            var u = Vector256.Create((float)(left + i)) + lanes - Vector256.Create(s.A.X);
            var squared = u * u + v * v;
            var dot = u * dx + v * dy;
            var t = one;
            if (projection == Projection.General && l2 > 0)
            {
                var numerator = r0 * dot + dr * squared;
                var denominator = r0 * Vector256.Create(l2) + dr * dot;
                if (!trailing && Avx.MoveMask(Avx.Or(Avx.CompareGreaterThan(numerator, zero),
                    Avx.CompareLessThanOrEqual(denominator, zero))) == 0) continue;
                t = Vector256.ConditionalSelect(Avx.CompareGreaterThan(denominator, zero),
                    Avx.Min(one, Avx.Max(zero, numerator / denominator)), one);
            }
            var a = u - t * dx;
            var b = v - t * dy;
            var r = r0 + t * dr;
            var dist = a * a + b * b;
            var old = depth != null && deferOpacity ? zero :
                Avx.ConvertToVector256Single(Avx2.ConvertToVector256Int32(Vector128.LoadUnsafe(ref first, (nuint)i)));
            Vector256<float> next;
            if (depth == null)
            {
                var half = Vector256.Create(.5f);
                next = Mask(weights, dist, hard, r + half, r * r, scale, limit);
                var prior = Mask(weights, squared, hard, r0 + half, r0 * r0, scale, limit);
                var gain = (full - old) * Avx.Max(zero, next - prior) / Avx.Max(one, full - prior);
                next = Avx.Max(old, Vector256.ConditionalSelect(Avx.CompareGreaterThan(old, prior),
                    old + Avx.RoundToNearestInteger(gain), next));
            }
            else
            {
                Vector256<float> peak, prior;
                if (projection == Projection.Tail ||
                    l2 > 0 && s.StartFlow >= s.EndFlow && Avx.MoveMask(Avx.CompareGreaterThan(t, zero)) == 0)
                {
                    // The radial mask and feed are both falling over this tile.
                    // Only the chord integral can add paint.
                    peak = prior = zero;
                }
                else if (doses != null)
                {
                    peak = OpticalMask(doses, dist, r, hard, scale, limit);
                    prior = l2 > 0 ? OpticalMask(doses, squared, r0, hard, scale, limit) : zero;
                }
                else
                {
                    // Feed changes along the segment. Project first, then convert
                    // coverage to optical depth, just as in the scalar integrator.
                    var amount = WeightAt(weights, dist, r, hard, scale, limit) * (flow + t * df);
                    if (!endpoint && (s.StartFlow != s.EndFlow || s.Start != s.End) &&
                        Avx.MoveMask(Avx.CompareLessThan(t, one)) != 0)
                    {
                        var ex = u - dx;
                        var ey = v - dy;
                        amount = Avx.Max(amount, WeightAt(weights, ex * ex + ey * ey,
                            Vector256.Create(s.End), hard, scale, limit) * Vector256.Create(s.EndFlow));
                    }
                    var initial = l2 > 0 ? WeightAt(weights, squared, r0, hard, scale, limit) * flow : zero;
                    if (Avx.MoveMask(Avx.CompareGreaterThan(amount, initial)) == 0)
                    {
                        if (!trailing) continue;
                        peak = prior = zero;
                    }
                    else
                    {
                        peak = Depth(amount);
                        prior = Depth(initial);
                    }
                }
                var deposit = Avx.Max(zero, peak - prior);
                if (trailing && Avx.MoveMask(Avx.CompareLessThan(dot, Vector256.Create(l2))) != 0)
                {
                    var along = u * ux + v * uy;
                    var across = v * ux - u * uy;
                    var phase = projection == Projection.Tail ? zero :
                        Avx.Min(one, Avx.Max(zero, along / Vector256.Create(length)));
                    var local = r0 + phase * dr;
                    var weight = hard ? Avx.Min(one, Avx.Max(zero, local - Vector256.Abs(across) + Vector256.Create(.5f))) :
                        Lookup(weights, across * across / (local * local) * scale, limit);
                    var feed = flow + phase * df;
                    var dose = Vector256.Create(.5f * DepthScale) * feed * (one - feed) * weight;
                    var extent = Vector256.Create(profile.Extent) * local;
                    var chord = Avx.Min(local, Avx.Sqrt(Avx.Max(zero, extent * extent - across * across)));
                    var hi = Avx.Min(chord, Avx.Max(zero, Vector256.Create(length) - along)) / local;
                    var lo = Avx.Min(chord, Avx.Max(zero, zero - along)) / local;
                    deposit += Avx.RoundToNearestInteger(dose * hi) - Avx.RoundToNearestInteger(dose * lo);
                }
                if (Avx.MoveMask(Avx.CompareGreaterThan(deposit, zero)) == 0) continue;
                ref var cell = ref depth[(y & 63) * 64 + ((left + i) & 63)];
                var total = Avx2.Min(Vector256.Create(20 * DepthScale),
                    Vector256.LoadUnsafe(ref cell) + Avx.ConvertToVector256Int32(deposit));
                total.StoreUnsafe(ref cell);
                if (deferOpacity) continue;
                next = OpacityAt(alpha, total);
            }
            StoreChanges(ref first, i, left, old, Avx.Max(old, next), ref firstX, ref lastX);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> OpacityAt(float* alpha, Vector256<int> total) =>
        Avx.RoundToNearestInteger(Lookup(alpha, Avx.ConvertToVector256Single(total) *
            Vector256.Create(DepthOpacity.Scale / (float)DepthScale), Vector256.Create(DepthOpacity.Values.Length - 1)));

    // The integrator only reads depth. Convert it to display coverage once
    // per batch, without quantizing or skipping any individual exposure.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void ResolveDepth(Span<ushort> row, int left, int y, int[] depth, ref int firstX, ref int lastX)
    {
        ref var first = ref row[0];
        fixed (float* alpha = DepthOpacity.Values)
        for (int i = 0; i < row.Length; i += 8)
        {
            var total = Vector256.LoadUnsafe(ref depth[(y & 63) * 64 + i]);
            if (Avx.TestZ(total, total)) continue;
            var old = Avx.ConvertToVector256Single(Avx2.ConvertToVector256Int32(Vector128.LoadUnsafe(ref first, (nuint)i)));
            StoreChanges(ref first, i, left, old, Avx.Max(old, OpacityAt(alpha, total)), ref firstX, ref lastX);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> WeightAt(float* table, Vector256<float> d2, Vector256<float> r,
        bool hard, Vector256<float> scale, Vector256<int> limit) =>
        hard ? Avx.Max(Vector256<float>.Zero, Avx.Min(Vector256.Create(1f), r - Avx.Sqrt(d2) + Vector256.Create(.5f))) :
        Lookup(table, d2 / (r * r) * scale, limit);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Depth(Vector256<float> alpha) =>
        Avx.RoundToNearestInteger(Vector256.Log(Avx.Max(Vector256.Create(1e-8f), Vector256.Create(1f) - alpha))
            * Vector256.Create((float)-DepthScale));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> OpticalMask(float* table, Vector256<float> d2, Vector256<float> r, bool hard,
        Vector256<float> scale, Vector256<int> limit)
    {
        var index = hard ? Avx.Max(Vector256<float>.Zero, r - Avx.Sqrt(d2) + Vector256.Create(.5f)) *
            Avx.ConvertToVector256Single(limit) : d2 / (r * r) * scale;
        return Avx.RoundToNearestInteger(Lookup(table, index, limit));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Lookup(float* table, Vector256<float> value, Vector256<int> end)
    {
        var position = Avx.Min(Avx.ConvertToVector256Single(end), value);
        var index = Avx2.Min(end - Vector256.Create(1), Avx.ConvertToVector256Int32WithTruncation(position));
        var lo = Avx2.GatherVector256(table, index, 4);
        var hi = Avx2.GatherVector256(table + 1, index, 4);
        return lo + (hi - lo) * (position - Avx.ConvertToVector256Single(index));
    }
}
