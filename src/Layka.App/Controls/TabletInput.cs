using Avalonia.Input;
using Layka.Painting;
using SkiaSharp;

namespace Layka.App.Controls;

internal static class TabletInput
{
    public static BrushSample Read(PointerPoint point, SKPoint position, double time, double calibration)
    {
        if (point.Pointer.Type != PointerType.Pen) return new(position, Time: time);
        var p = point.Properties;
        var pressure = calibration == 1 ? p.Pressure : (float)Math.Pow(p.Pressure, calibration);
        return new(position, pressure, p.XTilt, p.YTilt, p.Twist, time);
    }
}
