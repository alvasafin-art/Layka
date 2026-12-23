using SkiaSharp;

namespace Layka.Painting;

public enum BrushStabilizer { String, Adaptive }
public enum BrushCombine { Multiply, Cutout, Darken }
public enum BrushOrientation { Fixed, Direction, Tilt, Twist }

/// <summary>One device sample. Angles are in degrees, time in milliseconds, position in document pixels.</summary>
public readonly record struct BrushSample(SKPoint Position, float Pressure = 1, float TiltX = 0,
    float TiltY = 0, float Twist = 0, double Time = 0)
{
    internal float Tilt => Math.Min(1, MathF.Sqrt(TiltX * TiltX + TiltY * TiltY) / 65);
    public double Angle(BrushSettings brush, double direction = 0) => brush.TipAngle + (brush.Orientation switch
    {
        BrushOrientation.Direction => direction,
        BrushOrientation.Tilt when Tilt > .03f => -Math.Atan2(TiltY, TiltX) * 180 / Math.PI,
        BrushOrientation.Twist => -Twist,
        _ => 0
    });
    internal BrushSample Sanitized() => this with
    {
        Pressure = float.IsFinite(Pressure) ? Math.Clamp(Pressure, 0, 1) : 1,
        TiltX = float.IsFinite(TiltX) ? Math.Clamp(TiltX, -90, 90) : 0,
        TiltY = float.IsFinite(TiltY) ? Math.Clamp(TiltY, -90, 90) : 0,
        Twist = float.IsFinite(Twist) ? Twist % 360 : 0,
        Time = double.IsFinite(Time) ? Time : 0
    };
}

/// <summary>Per-stroke causal filter. No look-ahead, timers or dependence on the paint frame rate.</summary>
public struct BrushInput
{
    private BrushSample previous;
    private float velocity;
    public BrushSample Current { get; private set; }
    public SKPoint Pointer => previous.Position;
    public double Direction { get; private set; }

    public BrushInput(BrushSample first) => previous = Current = first.Sanitized();

    public bool Move(BrushSample input, BrushSettings brush, double zoom, bool stabilize = true)
    {
        input = input.Sanitized();
        zoom = Math.Clamp(zoom, .01, 1000);
        var elapsed = input.Time - previous.Time;
        var dt = elapsed > 0 ? Math.Clamp(elapsed, .25, 64) : 4;
        var pressure = input.Pressure;
        if (stabilize && brush.PressureSmoothing > 0)
        {
            var response = (float)(dt / (dt + 30 * brush.PressureSmoothing));
            pressure = Current.Pressure + response * (pressure - Current.Pressure);
        }
        var point = input.Position;
        if (stabilize && brush.Smoothing > 0)
        {
            var anchor = Current.Position;
            var delta = point - anchor;
            var distance = delta.Length * zoom;
            if (brush.Stabilizer == BrushStabilizer.Adaptive)
            {
                // Estimate speed in screen points/ms. A fast straight stroke catches up within
                // a few pixels, while light, slow motions retain a longer smoothing time.
                var speed = (point - previous.Position).Length * zoom / dt;
                velocity += (float)((speed - velocity) * dt / (12 + dt));
                var strength = brush.Smoothing * .01;
                var tau = 65 * strength * strength / (1 + 8 * velocity * velocity);
                var lag = Math.Min(tau / (tau + dt), 7 * strength / Math.Max(.001, distance));
                point -= new SKPoint(delta.X * (float)lag, delta.Y * (float)lag);
            }
            else
            {
                var ratio = distance <= brush.Smoothing ? 0 : (float)(1 - brush.Smoothing / distance);
                point = anchor + new SKPoint(delta.X * ratio, delta.Y * ratio);
            }
        }
        previous = input;
        var moved = point != Current.Position;
        if (moved && brush.Orientation == BrushOrientation.Direction)
            Direction = -Math.Atan2(point.Y - Current.Position.Y, point.X - Current.Position.X) * (180 / Math.PI);
        Current = input with { Position = point, Pressure = pressure };
        return moved;
    }
}

public sealed partial record BrushSettings
{
    public BrushStabilizer Stabilizer { get; init; }
    public BrushOrientation Orientation { get; init; }
    public double MinimumSize { get; init; } = .15;
    public double PressureCurve { get; init; } = 1;
    public double FlowCurve { get; init; } = 1;
    public BrushResponse? SizeResponse { get; init; }
    public BrushResponse? FlowResponse { get; init; }
    public double SpeedSize { get; init; }
    public double SpeedFlow { get; init; }
    public BrushMask? Secondary { get; init; }
    public BrushCombine Combine { get; init; }
    public double SecondaryScale { get; init; } = 1;
    public double SecondaryAngle { get; init; }
    public double SecondaryDepth { get; init; } = 1;
    public bool InvertSecondary { get; init; }
    public double Pickup { get; init; }
    public double Dilution { get; init; }
    public double Depletion { get; init; }
    public double PressureSmoothing { get; init; }
    public double TiltSize { get; init; }
    public double Scatter { get; init; }
    public double RotationJitter { get; init; }
    public double SizeJitter { get; init; }
    public BrushMask? Tip { get; init; }
    public BrushMask? Grain { get; init; }
    public double GrainDepth { get; init; } = .65;
    public double GrainScale { get; init; } = 1;
    public bool MovingGrain { get; init; }
    public bool InvertTip { get; init; }
    public bool InvertGrain { get; init; }

    internal static double Response(double pressure, double exponent) =>
        exponent == 1 ? pressure : Math.Pow(pressure, Math.Clamp(exponent, .2, 5));

    public double TiltScale(BrushSample sample) => 1 + sample.Tilt * TiltSize;
}
