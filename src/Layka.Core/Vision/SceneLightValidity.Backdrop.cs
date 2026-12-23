namespace Layka.Vision;

internal static partial class SceneLightValidity
{
    private static void Adapt(byte[] mask, float[] far, float[] normals, int w, int h, bool backdrop,
        CancellationToken cancellation)
    {
        // Look for a substantial subject with abrupt depth changes on both sides.
        // A wall or a floor sloping away from the viewer should not qualify on its own.
        var rows = 0;
        for (var y = h / 6; y < 2 * h / 3; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            var solid = 0;
            float left = 0, right = 0, rise = 0, fall = 0;
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                var near = 1 - far[i];
                if (x < w / 8) left += near;
                if (x >= w - w / 8) right += near;
                if (near > .42f && normals[3 * i + 1] > -.65f) solid++;
                if (x < 4) continue;
                rise = Math.Max(rise, far[i - 4] - far[i]);
                fall = Math.Max(fall, far[i] - far[i - 4]);
            }
            if (Math.Max(left, right) < .29f * (w / 8) && solid > .1f * w && Math.Min(rise, fall) > .2f) rows++;
        }
        if (rows > .2f * h && mask.All(v => v == 255))
            SeparateSubject(mask, far, normals, w, h, cancellation);
        else if (backdrop && rows < .12f * h)
            RecoverSurfaces(mask, far, normals, w, h, cancellation);
    }

    private static void SeparateSubject(byte[] mask, float[] far, float[] normals, int w, int h,
        CancellationToken cancellation)
    {
        var size = mask.Length;
        float Near(int i) => 1 - far[i];
        var visited = new bool[size];
        var queue = new int[size];
        var count = 0;
        void Push(int i)
        {
            if (visited[i]) return;
            visited[i] = true;
            queue[count++] = i;
        }
        void Flood(Func<int, int, bool> accepts)
        {
            for (var head = 0; head < count; head++)
            {
                if ((head & 4095) == 0) cancellation.ThrowIfCancellationRequested();
                var i = queue[head];
                void Visit(int j)
                {
                    if (!visited[j] && accepts(i, j)) Push(j);
                }
                if (i % w > 0) Visit(i - 1);
                if (i % w < w - 1) Visit(i + 1);
                if (i >= w) Visit(i - w);
                if (i < size - w) Visit(i + w);
            }
        }

        // Grow along continuous depth from the foreground, retaining upward-facing surfaces separately.
        for (var i = 0; i < 3 * size / 4; i++)
            if (Near(i) > .52f && normals[3 * i + 1] > -.65f) Push(i);
        if (count == 0) return;
        Flood((i, j) => Near(j) > .155f && MathF.Abs(far[j] - far[i]) < .074f);
        for (var i = 0; i < size; i++)
        {
            var floor = Smooth(.52f, .85f, -normals[3 * i + 1]) * Smooth(.04f, .18f, Near(i));
            var subject = visited[i] ? Smooth(.15f, .22f, Near(i)) : Smooth(.44f, .56f, Near(i));
            mask[i] = (byte)MathF.Round(255 * Math.Max(subject, floor));
        }

        // A front-facing plane surrounding all four edges can continue under printed text.
        float Tilt(int i) => MathF.Sqrt(normals[3 * i] * normals[3 * i] + normals[3 * i + 1] * normals[3 * i + 1]);
        bool Plane(int start, int stride, int length)
        {
            var hits = 0;
            for (var t = 0; t < length; t++)
                if (Tilt(start + t * stride) < .08f) hits++;
            return hits > .9f * length;
        }
        if (!Plane(0, 1, w) || !Plane(size - w, 1, w) || !Plane(0, w, h) || !Plane(w - 1, w, h)) return;
        // A front-facing subject can be coplanar in the normal prediction. In that
        // case depth is the only evidence separating it from the background.
        var hasRelief = false;
        for (var i = 0; i < count && !hasRelief; i++) hasRelief = Tilt(queue[i]) > .36f;
        if (!hasRelief) return;
        Array.Clear(visited);
        count = 0;
        for (var i = 0; i < size; i++)
            if ((i < w || i >= size - w || i % w == 0 || i % w == w - 1) && Tilt(i) < .18f) Push(i);
        Flood((_, j) => Tilt(j) < .18f);
        for (var y = 0; y < h; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                if (!visited[i] || mask[i] == 0) continue;
                var support = 0;
                for (var yy = Math.Max(y - 4, 0); yy <= Math.Min(y + 4, h - 1); yy++)
                for (var xx = Math.Max(x - 4, 0); xx <= Math.Min(x + 4, w - 1); xx++)
                    if (Tilt(yy * w + xx) > .36f) support++;
                mask[i] = (byte)MathF.Round(mask[i] * Smooth(.06f, .18f, Tilt(i)) * Smooth(1, 11, support));
            }
        }

        // Discard isolated flecks left on the surrounding plane.
        Array.Clear(visited);
        for (var i = 0; i < size; i++)
        {
            if (visited[i] || mask[i] == 0) continue;
            count = 0;
            Push(i);
            Flood((_, j) => mask[j] > 0);
            if (count < size * .0004f)
                for (var k = 0; k < count; k++) mask[queue[k]] = 0;
        }
    }

    private static void RecoverSurfaces(byte[] mask, float[] far, float[] normals, int w, int h,
        CancellationToken cancellation)
    {
        // Restore low-contrast surfaces supported by a neighbourhood of consistent foreground
        // depth, while rejecting flat distant patches without erasing fine silhouettes.
        var radius = Math.Max(3, Math.Max(w, h) / 115);
        for (var y = 0; y < h; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                var near = 1 - far[i];
                var distant = near < .24f && mask[i] > 0 && -normals[3 * i + 1] < .45f;
                if (!distant && (mask[i] == 255 || near < .26f || x < radius || y < radius ||
                    x >= w - radius || y >= h - radius)) continue;
                float support = 0, peak = near, minimum = near;
                for (var dy = -radius; dy <= radius; dy += radius)
                for (var dx = -radius; dx <= radius; dx += radius)
                {
                    var sample = 1 - far[Math.Clamp(y + dy, 0, h - 1) * w + Math.Clamp(x + dx, 0, w - 1)];
                    support += Smooth(.23f, .31f, sample);
                    peak = Math.Max(peak, sample);
                    minimum = Math.Min(minimum, sample);
                }
                if (distant)
                {
                    var edge = Smooth(.025f, .105f, peak - near);
                    mask[i] = (byte)MathF.Round(mask[i] * (edge * Smooth(0, .08f, peak) + (1 - edge) * Smooth(.14f, .24f, near)));
                }
                else
                {
                    var restore = Smooth(.26f, .36f, near) * Smooth(4, 8, support) * (1 - Smooth(.12f, .22f, peak - minimum));
                    mask[i] = Math.Max(mask[i], (byte)MathF.Round(255 * restore));
                }
            }
        }
    }
}
