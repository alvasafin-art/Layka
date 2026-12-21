using System.Numerics;
using Layka.Model;

namespace Layka.Vision;

/// <summary>Local two-surface models supported by a color edge and two distinct depth plateaus.</summary>
internal sealed class RelativeFogEdges
{
    private const int MaxReach = 9;
    private readonly MoGeMap map;
    private readonly int[] horizontal, vertical;
    private readonly Edge[] edges;

    internal readonly record struct SurfacePair(float Near, float Far, Vector3 FarColor, float Distant, float Confidence);

    private readonly record struct Edge(Vector2 Position, Vector2 TowardFar, float Reach, float Strength,
        float Near, float Far, Vector3 NearColor, Vector3 FarColor)
    {
        public float Weight(float x, float y)
        {
            var offset = new Vector2(x, y) - Position;
            var across = Vector2.Dot(offset, TowardFar);
            var tangent = offset.LengthSquared() - across * across;
            var distance = across * across + 2 * tangent;
            return Strength * (1 - SceneDepthSampler.Smooth(Reach * Reach * .62f, Reach * Reach, distance));
        }
    }

    public RelativeFogEdges(MoGeMap map)
    {
        this.map = map;
        horizontal = new int[map.Depth.Length];
        vertical = new int[map.Depth.Length];
        List<Edge> found = [];
        var horizontalStrength = new float[horizontal.Length];
        var verticalStrength = new float[vertical.Length];
        for (var y = 0; y < map.Height; y++)
        for (var x = 0; x < map.Width; x++)
        {
            if (x + 1 < map.Width) Find(x, y, 1, 0, horizontal, horizontalStrength);
            if (y + 1 < map.Height) Find(x, y, 0, 1, vertical, verticalStrength);
        }
        edges = found.ToArray();

        void Find(int x, int y, int dx, int dy, int[] owners, float[] strengths)
        {
            var color0 = Color(Index(0));
            var color1 = Color(Index(1));
            var jump = color1 - color0;
            if (jump.LengthSquared() < .005f) return;

            // Estimate the plate colors just outside the antialiased transition.
            // The depth model may spread the same transition over several more cells.
            var a = Color(Index(-1));
            var b = Color(Index(2));
            var line = b - a;
            var contrast = line.LengthSquared();
            var colorEvidence = SceneDepthSampler.Smooth(.01f, .055f, contrast) *
                SceneDepthSampler.Smooth(.18f, .44f, Vector3.Dot(jump, line) / Math.Max(contrast, 1e-6f));
            if (colorEvidence <= 0) return;

            float first = 0, second = 0, best = 0, reach = 0;
            var firstColor = a;
            var secondColor = b;
            for (var radius = 1; radius <= 7; radius += 2)
            {
                var left = x - dx * (radius + 2);
                var top = y - dy * (radius + 2);
                var right = x + dx * (radius + 3);
                var bottom = y + dy * (radius + 3);
                if (left < 0 || top < 0 || right >= map.Width || bottom >= map.Height) continue;
                var z0 = map.Depth[Index(-radius)];
                var z1 = map.Depth[Index(radius + 1)];
                var gap = MathF.Abs(z1 - z0);
                if (!(gap > .04f)) continue;
                var outer0 = map.Depth[Index(-radius - 2)];
                var outer1 = map.Depth[Index(radius + 3)];
                var outside = MathF.Abs(z0 - outer0) + MathF.Abs(z1 - outer1);
                // A continuous sloped surface has comparable slopes inside and
                // outside the edge. Keep its interpolated depth, even on a color seam.
                var slope = outside * (2 * radius + 1) / (4 * gap);
                var merit = SceneDepthSampler.Smooth(.05f, .14f, gap) *
                    (1 - SceneDepthSampler.Smooth(.30f, .78f, slope));
                // When more than one window has stable sides, favor the one
                // that explains more of the depth transition.
                merit *= Math.Min(1, gap / Math.Max(.05f, MathF.Abs(outer1 - outer0)));
                if (!(merit > best)) continue;
                (first, second, best, reach) = ((z0 + outer0) * .5f, (z1 + outer1) * .5f, merit, radius + 2);
                firstColor = Color(Index(-radius));
                secondColor = Color(Index(radius + 1));
            }
            if (best <= 0) return;
            var plateAxis = secondColor - firstColor;
            var plateContrast = plateAxis.LengthSquared();
            var agreement = SceneDepthSampler.Smooth(.26f, .78f,
                Vector3.Dot(plateAxis, line) / MathF.Sqrt(Math.Max(plateContrast * contrast, 1e-12f)));
            if (agreement <= 0 || plateContrast < .007f) return;
            var position = new Vector2(x + dx * .5f, y + dy * .5f);
            var normal = new Vector2(dx, dy);
            var confidence = best * colorEvidence * agreement;
            var edge = first < second
                ? new Edge(position, normal, reach, confidence, first - 1, second - 1, firstColor, secondColor)
                : new Edge(position, -normal, reach, confidence, second - 1, first - 1, secondColor, firstColor);
            var evidence = MathF.Sqrt(jump.LengthSquared() * plateContrast) * MathF.Abs(first - second);
            found.Add(edge);
            for (var row = Math.Max(0, y - MaxReach); row <= Math.Min(map.Height - 1, y + MaxReach); row++)
            for (var col = Math.Max(0, x - MaxReach); col <= Math.Min(map.Width - 1, x + MaxReach); col++)
            {
                var i = row * map.Width + col;
                var strength = edge.Weight(col, row) * evidence /
                    (1 + .2f * Vector2.DistanceSquared(new(col, row), position));
                if (strength <= strengths[i]) continue;
                strengths[i] = strength;
                owners[i] = found.Count;
            }

            int Index(int offset) => Math.Clamp(y + dy * offset, 0, map.Height - 1) * map.Width +
                Math.Clamp(x + dx * offset, 0, map.Width - 1);
        }
    }

    public SurfacePair At(float x, float y, float depth, Vector3 color)
    {
        var index = (int)y * map.Width + (int)x;
        var a = Read(horizontal[index], x, y, depth, color);
        var b = Read(vertical[index], x, y, depth, color);
        return a.Confidence >= b.Confidence ? a : b;
    }

    private SurfacePair Read(int i, float x, float y, float depth, Vector3 color)
    {
        if (i == 0) return default;
        var edge = edges[i - 1];
        var axis = edge.FarColor - edge.NearColor;
        var delta = color - edge.NearColor;
        var length = axis.LengthSquared();
        var along = Math.Clamp(Vector3.Dot(delta, axis) / length, 0, 1);
        var position = new Vector2(x - .5f, y - .5f);
        var side = Vector2.Dot(position - edge.Position, edge.TowardFar);
        // Projection recovers fractional coverage in the optical edge. Away
        // from it, a patch of similarly colored texture cannot change sides.
        var farSide = SceneDepthSampler.Smooth(.8f, 1.7f, side);
        var nearSide = SceneDepthSampler.Smooth(.8f, 1.7f, -side);
        var distant = Math.Clamp(along, farSide, 1 - nearSide);
        var consistent = (1 - farSide * SceneDepthSampler.Smooth(.18f, .65f, 1 - along)) *
            (1 - nearSide * SceneDepthSampler.Smooth(.18f, .65f, along));
        var error = (delta - axis * along).LengthSquared() / length;
        var between = Math.Clamp((depth - edge.Near) / (edge.Far - edge.Near), 0, 1);
        // A solid near-depth sample is still part of the subject, even if
        // its color resembles another edge's background plate.
        var confidence = edge.Weight(position.X, position.Y) * consistent * (1 - SceneDepthSampler.Smooth(.025f, .28f, error)) *
            SceneDepthSampler.Smooth(.09f, .24f, between);
        return new(edge.Near, edge.Far, edge.FarColor, distant, confidence);
    }

    internal Vector3 Guide(float x, float y)
    {
        var px = Math.Clamp(x - .5f, 0, map.Width - 1);
        var py = Math.Clamp(y - .5f, 0, map.Height - 1);
        var left = (int)px;
        var top = (int)py;
        var right = Math.Min(left + 1, map.Width - 1);
        var bottom = Math.Min(top + 1, map.Height - 1);
        var upper = Vector3.Lerp(Color(top * map.Width + left), Color(top * map.Width + right), px - left);
        var lower = Vector3.Lerp(Color(bottom * map.Width + left), Color(bottom * map.Width + right), px - left);
        return Vector3.Lerp(upper, lower, py - top);
    }

    private Vector3 Color(int i) => new(map.Normal[i * 3], map.Normal[i * 3 + 1], map.Normal[i * 3 + 2]);
}
