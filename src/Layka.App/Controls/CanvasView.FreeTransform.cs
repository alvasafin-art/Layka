using Avalonia.Input;
using Layka.Editing;
using SkiaSharp;

namespace Layka.App.Controls;

internal enum TransformMode { Scale, Rotate, Skew, Distort, Perspective, Warp }

public sealed partial class CanvasView
{
    internal bool ConstrainObjectSize { get; set; } = true;
    internal TransformMode FreeMode { get; set; }
    private bool draggingPivot;
    private SKPoint pivotStart;

    private bool BeginFreeTransformGesture(KeyModifiers modifiers)
    {
        if (session?.FreeTransform is not { } free || session.Transform is not { } transform) return false;
        var current = HitFrame(transform.Corners(), pressScreen, allowRotate: true);
        draggingPivot = Distance(ToScreen(free.Pivot), pressScreen) <= 6 &&
            (Math.Min(transform.Frame.Width, transform.Frame.Height) * UnitsPerPixel > 18 || modifiers.HasFlag(KeyModifiers.Alt)) &&
            (current is TransformHandle.Move or TransformHandle.None || modifiers.HasFlag(KeyModifiers.Alt));
        pivotStart = free.Pivot;
        handle = current == TransformHandle.None ? TransformHandle.Rotate : current;
        if (FreeMode == TransformMode.Rotate && handle != TransformHandle.Move) handle = TransformHandle.Rotate;
        var distort = modifiers.HasFlag(KeyModifiers.Control) || FreeMode is TransformMode.Distort or TransformMode.Perspective or TransformMode.Skew;
        ConfigureDistortion(distort);
        drag = Drag.Transform;
        return true;
    }

    private bool HandleFreeTransformKey(KeyEventArgs e)
    {
        if (session?.FreeTransform == null) return false;
        if (e.Key is Key.Enter or Key.Escape)
        {
            if (!IsDragging || e.Key == Key.Escape) FinishFreeTransform(e.Key == Key.Enter);
            return true;
        }
        if (session.WarpEdit == null && !IsDragging && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift &&
            e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            var amount = e.KeyModifiers == KeyModifiers.Shift ? 10 : 1;
            session.Transform!.MoveBy(e.Key == Key.Left ? -amount : e.Key == Key.Right ? amount : 0,
                e.Key == Key.Up ? -amount : e.Key == Key.Down ? amount : 0);
            session.EndTransformGesture();
            ToolStateChanged?.Invoke();
            return true;
        }
        return false;
    }

    internal void FinishFreeTransform(bool keep)
    {
        if (session?.FreeTransform == null || keep && IsDragging) return;
        drag = Drag.None;
        draggingPivot = false;
        guides.Clear();
        warpDragStart = null;
        warpNode = -1;
        transformSelection = null;
        if (keep)
        {
            try { session.CommitTransform(); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            { Problem?.Invoke(error.Message); }
        }
        else session.CancelTransform();
        UpdateCursor();
        InvalidateCanvas();
        ToolStateChanged?.Invoke();
        Focus();
    }
}
