using System.Diagnostics;
using Layka.Painting;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Core.Tests;

public class BrushReplayTimingTests
{
    // Voluntary CPU microbenchmark. Keep display, composition and device latency separate.
    [Fact]
    public void Measure_warm_dabs_on_a_fixed_trace()
    {
        if (Environment.GetEnvironmentVariable("LAYKA_BRUSH_TIMING") is not { } path) return;
        using var target = Pixels.NewColor(2048, 1536);
        var cases = new[] { 12, 150, 500 }.Select(size => new BrushPreset($"{size}px",
            BrushSettings.PaintDefaults with { Size = size, Flow = .42 }));
        foreach (var (name, brush, _) in cases.Concat(BrushPresets.All.Where(p =>
            p.Name is "Dry bristles" or "Gouache" or "Broken chalk" or "Speed ink")))
        {
            var times = new List<double>();
            for (var cycle = 0; cycle < 9; cycle++)
            {
                using var stroke = new BrushStroke(target, brush, BrushMode.Paint, SKColors.Black);
                using var working = stroke.Working;
                for (var i = 0; i <= 180; i++)
                {
                    var point = new SKPoint(260 + 8 * i, 750 + MathF.Sin(i * .05f) * 180);
                    var pressure = .65f + .35f * MathF.Sin(i * .03f);
                    var start = Stopwatch.GetTimestamp();
                    stroke.AddSample(new(point, pressure, Time: i * 4));
                    if (cycle >= 3 && i > 0) times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                }
            }
            times.Sort();
            File.AppendAllText(path, $"{name} n={times.Count} p50={times[times.Count / 2 - 1]:F4} p95={times[times.Count * 95 / 100 - 1]:F4} ms\n");
        }
    }
}
