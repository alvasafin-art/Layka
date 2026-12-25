namespace Layka.Painting;

public sealed record BrushPreset(string Name, BrushSettings Settings, bool RestoreSize = true);

public static class BrushPresets
{
    private static readonly BrushMask Paper = MakePaper();
    private static readonly BrushMask Bristles = MakeBristles();

    public static IReadOnlyList<BrushPreset> All { get; } = [
        new("Soft", BrushSettings.PaintDefaults with { Hardness = 0 }, RestoreSize: false),
        new("Hard", BrushSettings.PaintDefaults with { Hardness = 1 }, RestoreSize: false),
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
        }),
        new("Gouache", BrushSettings.PaintDefaults with
        {
            Size = 60, Hardness = .68, Spacing = .11, MinimumSize = .45, PressureFlow = true,
            Flow = .66, Pickup = .38, Dilution = .15, Depletion = .17, Grain = Paper, GrainDepth = .2
        }),
        new("Loaded flat", BrushSettings.PaintDefaults with
        {
            Size = 78, Tip = Bristles, MinimumSize = .55, Orientation = BrushOrientation.Direction,
            Angle = 90, Spacing = .06, Pickup = .58, Depletion = .24, PressureFlow = true, Flow = .76
        }),
        new("Broken chalk", BrushSettings.PaintDefaults with
        {
            Size = 48, Secondary = Bristles, SecondaryAngle = 27, SecondaryDepth = .88, SecondaryScale = 1.4,
            Hardness = .53, Spacing = .14, Grain = Paper, GrainDepth = .84, Flow = .59, RotationJitter = 12
        }),
        new("Speed ink", BrushSettings.PaintDefaults with
        {
            Size = 22, Hardness = 1, Smoothing = 40, MinimumSize = .06, SpeedSize = .72,
            PressureSmoothing = .13, SizeResponse = new(.17, .55, .9)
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
