using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Layka.Painting;

namespace Layka.App.Controls;

internal sealed class BrushCurve : Control
{
    private const double MarginSize = 10;
    private readonly Action<BrushResponse> apply;
    private IPointer? pointer;
    private int index = 2;
    private BrushResponse curve;

    internal BrushCurve(string label, BrushResponse initial, Action<BrushResponse> apply)
    {
        Height = 106;
        Focusable = true;
        AutomationProperties.SetName(this, Locale.T(label));
        Locale.Tip(this, "Drag a point or use the arrow keys. Double-click to reset.");
        this.apply = apply;
        curve = initial;
    }

    private double W => Math.Max(1, Bounds.Width - 2 * MarginSize);
    private double H => Bounds.Height - 2 * MarginSize;
    private Point Map(double x, double y) => new(MarginSize + W * x, MarginSize + H * (1 - y));

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(Palette.FieldEditing, null, new Rect(Bounds.Size), 6, 6);
        var grid = new Pen(Palette.Selected);
        for (int i = 1; i < 4; i++)
        {
            context.DrawLine(grid, Map(0, .25 * i), Map(1, .25 * i));
            context.DrawLine(grid, Map(.25 * i, 0), Map(.25 * i, 1));
        }
        context.DrawLine(grid, Map(0, 0), Map(1, 1));
        var path = new StreamGeometry();
        using (var lines = path.Open())
        {
            lines.BeginFigure(Map(0, 0), false);
            for (int i = 1; i <= 96; i++) lines.LineTo(Map(i / 96d, curve.Evaluate(i / 96d)));
            lines.EndFigure(false);
        }
        var line = new Pen(Palette.Accent, 2);
        context.DrawGeometry(null, line, path);
        for (int i = 1; i < 4; i++)
            context.DrawEllipse(i == index && IsFocused ? Palette.Foreground : Palette.FieldEditing,
                line, Map(.25 * i, curve.Point(i)), 5, 5);
    }

    private void Move(double y)
    {
        var value = Math.Round(Math.Clamp(y, 0, 1), 2);
        curve = index switch
        {
            1 => curve with { Light = value },
            2 => curve with { Medium = value },
            _ => curve with { Firm = value }
        };
        apply(curve);
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (pointer != null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();
        if (e.ClickCount == 2)
        {
            curve = BrushResponse.FromExponent(1);
            apply(curve);
            InvalidateVisual();
        }
        else
        {
            var p = e.GetPosition(this);
            index = Math.Clamp((int)Math.Round(4 * (p.X - MarginSize) / W), 1, 3);
            pointer = e.Pointer;
            pointer.Capture(this);
            Move(1 - (p.Y - MarginSize) / H);
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (pointer == e.Pointer) Move(1 - (e.GetPosition(this).Y - MarginSize) / H);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (pointer == e.Pointer) e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if (pointer == e.Pointer) pointer = null;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Left: index = Math.Max(1, index - 1); break;
            case Key.Right: index = Math.Min(3, index + 1); break;
            case Key.Up: case Key.Down:
                Move(curve.Point(index) + (e.Key == Key.Up ? 1 : -1) * (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? .1 : .01));
                break;
            default: return;
        }
        InvalidateVisual();
        e.Handled = true;
    }
}
