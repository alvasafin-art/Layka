namespace Layka.Painting;

public sealed record BrushPreset(string Name, BrushSettings Settings);

public static class BrushPresets
{
    private static readonly BrushMask Paper = MakePaper();
    private static readonly BrushMask Bristles = MakeBristles();

    public static IReadOnlyList<BrushPreset> All { get; } = [
        new("Soft", BrushSettings.PaintDefaults with { Hardness = 0 }),
        new("Hard", BrushSettings.PaintDefaults with { Hardness = 1 }),
        new("Studio ink", BrushSettings.PaintDefaults with
        {
            Size = 14, Hardness = 1, MinimumSize = .02, PressureCurve = 1.35, PressureSmoothing = .18, Smoothing = 47
        }),
        new("Graphite", BrushSettings.PaintDefaults with
        {
            Size = 6, MinimumSize = .28, Hardness = .7, PressureFlow = true, Flow = .36, Spacing = .08,
            Grain = Paper, GrainDepth = .86, TiltSize = 2, Roundness = .58, Orientation = BrushOrientation.Tilt
        }),
        new("Broad nib", BrushSettings.PaintDefaults with
        {
            Size = 34, Angle = 35, Roundness = .18, Hardness = 1, MinimumSize = .65, Smoothing = 35
        }),
        new("Dry bristles", BrushSettings.PaintDefaults with
        {
            Size = 68, Tip = Bristles, Spacing = .07, Flow = .38, PressureFlow = true,
            Grain = Paper, GrainDepth = .42, MinimumSize = .4, Angle = 12
        }),
        new("Charcoal", BrushSettings.PaintDefaults with
        {
            Size = 42, Hardness = .28, Flow = .35, PressureFlow = true, Roundness = .55, Spacing = .09,
            Grain = Paper, GrainScale = 1.6, GrainDepth = .95, Scatter = .05, RotationJitter = 18, TiltSize = 1
        }),
        new("Fine spray", BrushSettings.PaintDefaults with
        {
            Size = 7, Hardness = .84, Scatter = 3.5, SizeJitter = .85, PressureFlow = true, Spacing = .12
        })
    ];

    public static BrushMask? Resource(string id) => Paper.Id == id ? Paper : Bristles.Id == id ? Bristles : null;

    private static BrushMask MakePaper()
    {
        var samples = new byte[128 * 128];
        new Random(351).NextBytes(samples);
        return new(128, 128, samples);
    }

    private static BrushMask MakeBristles()
    {
        var random = new Random(193);
        var samples = new byte[128 * 64];
        for (var x = 1; x < 127; x++)
        {
            var strength = (float)random.NextDouble();
            var length = random.Next(9, 31);
            for (var y = 32 - length; y <= 32 + length; y++)
                samples[y * 128 + x] = (byte)(255 * strength * strength * (1 - Math.Abs(y - 32f) / length));
        }
        return new(128, 64, samples);
    }
}
