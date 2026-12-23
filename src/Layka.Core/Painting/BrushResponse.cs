namespace Layka.Painting;

/// <summary>Output at 25%, 50% and 75% input. Endpoints stay at zero and one.</summary>
public readonly record struct BrushResponse(double Light, double Medium, double Firm)
{
    public static BrushResponse FromExponent(double power) => new(Math.Pow(.25, power), Math.Pow(.5, power), Math.Pow(.75, power));
    internal bool Valid() => Light is >= 0 and <= 1 && Medium is >= 0 and <= 1 && Firm is >= 0 and <= 1;

    public double Point(int i) => i switch { <= 0 => 0, 1 => Light, 2 => Medium, 3 => Firm, _ => 1 };

    // Piecewise Hermite interpolation with constrained tangents. Flat spots and local extrema
    // have a zero tangent so even a reversed response cannot overshoot a control point.
    public double Evaluate(double pressure)
    {
        var x = 4 * Math.Clamp(pressure, 0, 1);
        var i = Math.Min((int)x, 3);
        var t = x - i;
        var a = Point(i);
        var b = Point(i + 1);
        var d = b - a;
        static double Slope(double left, double right) => left * right > 0 ? 2 * left * right / (left + right) : 0;
        var m = i == 0 ? d : Slope(a - Point(i - 1), d);
        var n = i == 3 ? d : Slope(d, Point(i + 2) - b);
        return Math.Clamp(a + t * (m + t * (3 * d - 2 * m - n + t * (m + n - 2 * d))), 0, 1);
    }
}
