using SkiaSharp;

namespace Layka.Model;

public enum LightCoverage { Automatic, SubjectAndBackground, DepthOnly }
public enum ExposureRegion { Automatic, SubjectWithinDepth, DepthOnly }

/// <summary>Exposure in stops, shared across all directional lights in this effect.</summary>
public sealed record SceneExposure
{
    public bool Linked { get; init; } = true;
    public float Subject { get; init; }
    public float Background { get; init; }
    public ExposureRegion Region { get; init; }
    public float Split { get; init; } = .62f;
    public float Softness { get; init; } = .12f;

    internal SceneExposure Validated()
    {
        static float Stops(float value) => float.IsFinite(value) ? Math.Clamp(value, -4, 2) : 0;
        return this with
        {
            Subject = Stops(Subject), Background = Stops(Linked ? Subject : Background),
            Region = Enum.IsDefined(Region) ? Region : ExposureRegion.Automatic,
            Split = float.IsFinite(Split) ? Math.Clamp(Split, 0, 1) : .62f,
            Softness = float.IsFinite(Softness) ? Math.Clamp(Softness, .01f, .7f) : .12f
        };
    }
}

/// <summary>Position and beam target use canvas fractions. Depth is relative to the registered scene.</summary>
public sealed record SceneLightControls
{
    public SKPoint Position { get; init; } = new(.28f, .19f);
    public SKPoint Aim { get; init; } = new(.64f, .65f);
    public float Depth { get; init; } = .12f;
    public float Intensity { get; init; } = .85f;
    public float Softness { get; init; } = .42f;
    public float Area { get; init; } = .64f;
    public float Rays { get; init; }
    public uint Color { get; init; } = 0xffffe6bb;
    public bool Directional { get; init; }
    public SKPoint Direction { get; init; } = new(-.56f, -.40f);
    public float Concentration { get; init; } = .26f;
    [System.Text.Json.Serialization.JsonIgnore] public SKBitmap? Mask { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public LayerTransform? MaskPlacement { get; init; }
    public float SurfaceTexture { get; init; }

    public LightCoverage Coverage { get; init; }
    public float BackgroundFill { get; init; }
    public float Reach { get; init; } = 1;
    public float DepthSoftness { get; init; } = .12f;

    internal SceneLightControls Validated()
    {
        static float Limit(float value, float fallback, float min = 0, float max = 1) =>
            float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
        static SKPoint Place(SKPoint point, float x, float y) =>
            new(Limit(point.X, x, -.5f, 1.5f), Limit(point.Y, y, -.5f, 1.5f));
        var tilt = new SKPoint(Limit(Direction.X, -.56f, -1, 1), Limit(Direction.Y, -.40f, -1, 1));
        var radius = Math.Max(1, MathF.Sqrt(tilt.X * tilt.X + tilt.Y * tilt.Y));
        return this with
        {
            Position = Place(Position, .28f, .19f), Aim = Place(Aim, .64f, .65f),
            Depth = Limit(Depth, .12f, -.35f, 1), Intensity = Limit(Intensity, .85f, 0, 4),
            Softness = Limit(Softness, .42f), Area = Limit(Area, .64f, .06f, 1.5f),
            Rays = Limit(Rays, 0), Color = Color | 0xff000000,
            Direction = new(tilt.X / radius, tilt.Y / radius),
            Coverage = Enum.IsDefined(Coverage) ? Coverage : LightCoverage.Automatic,
            BackgroundFill = Limit(BackgroundFill, 0), Reach = Limit(Reach, 1),
            DepthSoftness = Limit(DepthSoftness, .12f, .01f, .7f),
            Concentration = Limit(Concentration, .26f), SurfaceTexture = Limit(SurfaceTexture, 0)
        };
    }
}
